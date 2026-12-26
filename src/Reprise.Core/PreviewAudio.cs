namespace Reprise.Core;

public enum RepeatMode { Off, Continuous, RepeatOnce }

/// <summary>Half-open interval in PCM frames per channel.</summary>
public sealed record LoopRegion(string Name, int Start, int End, RepeatMode Mode)
{
    public bool RepeatFromStart { get; init; }
    public int ReturnFrame => RepeatFromStart ? 0 : Start;

    public LoopRegion MovePoint(bool start, int frame, int frames)
    {
        Validate(frames);
        return start ? this with { Start = Math.Clamp(frame, 0, End - 1) }
            : this with { End = Math.Clamp(frame, Start + 1, frames) };
    }

    public void Validate(int frames)
    {
        if (Start < 0 || End <= Start || End > frames || !Enum.IsDefined(Mode))
            throw new ArgumentOutOfRangeException(nameof(End), "Choose a nonempty interval inside the song.");
    }
}

public sealed record PreviewAudio(byte[] Pcm, int Rate, int Channels, float[] Envelope, WemLoop? FileLoop)
{
    public int FrameBytes => Channels * sizeof(short);
    public int Frames => Pcm.Length / FrameBytes;

    // Keep waveform and seek operations in memory for a single song. Refuse oversized or untrusted counts.
    private const int MaxBytes = 192 * 1024 * 1024;

    public static PreviewAudio Join(PreviewAudio intro, PreviewAudio theme, double introMs, CancellationToken token)
    {
        if (intro.Rate != theme.Rate || intro.Channels != theme.Channels ||
            intro.FileLoop != null || theme.FileLoop != null)
            throw new InvalidDataException("Set preview needs matching rates and channels without file loops.");
        if (Math.Round(introMs * intro.Rate / 1000, MidpointRounding.AwayFromZero) != intro.Frames)
            throw new InvalidDataException("The original intro length does not match the bank. Inspect the media first.");
        if (intro.Pcm.Length > MaxBytes - theme.Pcm.Length)
            throw new InvalidDataException("This combined preview exceeds 192 MiB.");
        token.ThrowIfCancellationRequested();
        byte[] joined = new byte[intro.Pcm.Length + theme.Pcm.Length];
        intro.Pcm.CopyTo(joined, 0);
        theme.Pcm.CopyTo(joined, intro.Pcm.Length);
        return Create(joined, intro.Rate, intro.Channels, null, token);
    }

    public static async Task<PreviewAudio> LoadAsync(string path, string ffmpeg, string vgmstream, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        bool wem = path.EndsWith(".wem", StringComparison.OrdinalIgnoreCase);
        var source = wem ? WemInspector.InspectFile(path, token) : null;
        if (source?.HasErrors == true)
            throw new InvalidDataException(source.Diagnostic!.Message);
        var info = source?.Metadata;
        var replacement = wem ? null : ReplacementAudioInspector.InspectFile(path, token);
        if (replacement?.HasErrors == true)
            throw new InvalidDataException(replacement.Diagnostic!.Message);
        long rate = info == null ? replacement!.Metadata!.SampleRateHz : info.SampleRateHz;
        int channels = info == null ? replacement!.Metadata!.Channels : info.Channels;
        long frames = info?.SampleCount ?? replacement!.Metadata!.SampleCount;
        if (rate is < 8000 or > 192000 || channels is < 1 or > 2 || frames <= 0 || frames > MaxBytes / (channels * 2))
            throw new InvalidDataException("Preview supports up to 192 MiB of mono or stereo PCM at 8–192 kHz.");
        int length = (int)frames * channels * sizeof(short);
        byte[] pcm;
        var direct = info ?? (replacement?.Metadata is { Codec: "WAV PCM", BitsPerSample: 16 }
            ? WemInspector.InspectFile(path, token).Metadata : null);
        if (direct is { FormatTag: 1 } && direct.SampleCount == frames)
        {
            input.Position = direct.DataOffset;
            pcm = new byte[length];
            await input.ReadExactlyAsync(pcm, token);
        }
        else
        {
            string decoder = wem ? vgmstream : ffmpeg;
            if (!File.Exists(decoder))
                throw new IOException($"Choose {(wem ? "vgmstream-cli" : "FFmpeg")} in Game settings to preview this audio.");
            var temp = Directory.CreateTempSubdirectory("Reprise-Preview-");
            try
            {
                if (wem)
                {
                    string wave = Path.Combine(temp.FullName, "preview.wav");
                    await AudioConversionTools.RunAsync(decoder, temp.FullName, ["-i", "-W", "1", "-o", wave, path], token);
                    var decoded = WemInspector.InspectFile(wave, token).Metadata;
                    if (decoded is not { FormatTag: 1 } || decoded.SampleCount != frames ||
                        decoded.Channels != channels || decoded.SampleRateHz != rate)
                        throw new InvalidDataException("Decoded WEM does not match its sample count, channels or rate.");
                    using var stream = File.OpenRead(wave);
                    stream.Position = decoded.DataOffset;
                    pcm = new byte[length];
                    await stream.ReadExactlyAsync(pcm, token);
                }
                else
                {
                    string raw = Path.Combine(temp.FullName, "preview.pcm");
                    await new AudioConversionTools(decoder, "").DecodeAsync(path, raw, (int)rate, channels,
                        length + 65536L, token);
                    if (new FileInfo(raw).Length != length)
                        throw new InvalidDataException("Decoded length differs from the file metadata.");
                    pcm = await File.ReadAllBytesAsync(raw, token);
                }
            }
            finally
            {
                temp.Delete(recursive: true);
            }
        }
        return Create(pcm, (int)rate, channels, info?.Loop, token);
    }

    private static PreviewAudio Create(byte[] pcm, int rate, int channels, WemLoop? loop, CancellationToken token)
    {
        long frames = pcm.Length / (channels * sizeof(short));
        // Short-window RMS preserves dynamics even when peak-limited music hits full scale throughout.
        float[] envelope = new float[Math.Min(frames, 4096)];
        for (int i = 0; i < envelope.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            int first = (int)(i * frames / envelope.Length) * channels;
            int last = (int)((i + 1) * frames / envelope.Length) * channels;
            long energy = 0;
            for (int j = first; j < last; j++)
            {
                int value = BitConverter.ToInt16(pcm, j * 2);
                energy += value * value;
            }
            envelope[i] = (float)Math.Sqrt((double)energy / (last - first)) / 32768f;
        }
        return new(pcm, rate, channels, envelope, loop);
    }
}

/// <summary>Serializes timeline edits with audio-device reads, including loops inside a single buffer.</summary>
public sealed class PreviewCursor(PreviewAudio audio)
{
    private readonly Lock gate = new();
    private int position;
    private LoopRegion? region;
    private bool repeated;
    private AudioFades fades;

    public void SetFades(AudioFades value)
    {
        value.Validate();
        lock (gate) fades = value;
    }

    public int Position { get { lock (gate) return position; } }

    public void Seek(int frame)
    {
        lock (gate)
        {
            position = Math.Clamp(frame, 0, audio.Frames);
            repeated = false;
        }
    }

    public void SetRegion(LoopRegion value)
    {
        value.Validate(audio.Frames);
        lock (gate)
        {
            region = value;
            repeated = false;
        }
    }

    public int Read(Span<byte> output)
    {
        lock (gate)
        {
            int written = 0;
            while (output.Length - written >= audio.FrameBytes)
            {
                bool repeat = region != null && position <= region.End &&
                    (region.Mode == RepeatMode.Continuous || region.Mode == RepeatMode.RepeatOnce && !repeated);
                if (repeat && position == region!.End)
                {
                    position = region.ReturnFrame;
                    repeated = true;
                }
                int stop = repeat ? region!.End : audio.Frames;
                int frames = Math.Min((output.Length - written) / audio.FrameBytes, stop - position);
                if (frames <= 0)
                    break;
                int bytes = frames * audio.FrameBytes;
                var block = output.Slice(written, bytes);
                audio.Pcm.AsSpan(position * audio.FrameBytes, bytes).CopyTo(block);
                int end = region is { Mode: RepeatMode.Continuous } ? region.End : audio.Frames;
                fades.Apply(block, position, end, audio.Rate, audio.Channels);
                written += bytes;
                position += frames;
            }
            return written;
        }
    }
}

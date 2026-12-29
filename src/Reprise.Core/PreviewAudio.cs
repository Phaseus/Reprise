namespace Reprise.Core;

public enum RepeatMode { Off, Continuous, RepeatOnce }

/// <summary>Half-open interval in PCM frames per channel.</summary>
public sealed record LoopRegion(string Name, int Start, int End, RepeatMode Mode)
{
    public const int MaxCrossfadeMs = 250;
    public bool RepeatFromStart { get; init; }
    public int ReturnFrame => RepeatFromStart ? 0 : Start;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int CrossfadeMs { get; init; }

    /// <summary>Limit the overlap to half the repeat. Shortening a loop preserves the requested duration.</summary>
    public int CrossfadeFrames(int rate)
    {
        if (Mode == RepeatMode.Off || CrossfadeMs == 0) return 0;
        int frames = Math.Min((End - ReturnFrame) / 2, (int)Math.Round((decimal)CrossfadeMs * rate / 1000, MidpointRounding.AwayFromZero));
        return frames < 2 ? 0 : frames;
    }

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
        if (CrossfadeMs is < 0 or > MaxCrossfadeMs)
            throw new ArgumentOutOfRangeException(nameof(CrossfadeMs), "Choose a loop crossfade from 0 to 250 ms.");
    }
}

public sealed record PreviewAudio(byte[] Pcm, int Rate, int Channels, float[] Envelope, WemLoop? FileLoop)
{
    public int FrameBytes => Channels * sizeof(short);
    public int Frames => Pcm.Length / FrameBytes;

    internal void Render(Span<byte> output, int position, int end, AudioFades fades, double gain, LoopCrossfade crossfade)
    {
        Pcm.AsSpan(position * FrameBytes, output.Length).CopyTo(output);
        crossfade.Apply(output, position, Channels);
        fades.Apply(output, position, end, Rate, Channels, gain);
    }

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
        // Keep an overview sample at least every 128 frames. The editor reads the
        // PCM directly for closer views, where each column spans only a few frames.
        const int maxWindow = 128;
        float[] envelope = new float[Math.Min(frames, Math.Max(4096, (frames + maxWindow - 1) / maxWindow))];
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
    private double linearGain = 1;
    private LoopCrossfade crossfade;
    private LoopAudition? audition;

    public void SetFades(AudioFades value)
    {
        value.Validate();
        lock (gate) fades = value;
    }

    public void SetVolumeMatch(VolumeMatch? match)
    {
        double gain = match?.LinearGain ?? 1;
        lock (gate) linearGain = gain;
    }

    public int Position { get { lock (gate) return audition?.Frame ?? position; } }
    public bool Auditioning { get { lock (gate) return audition != null; } }

    /// <summary>Listen across B repeatedly without consuming the normal playhead or repeat count.</summary>
    public void SetAudition(bool enabled, LoopRegion? suggestion = null)
    {
        lock (gate)
        {
            var preview = suggestion ?? region;
            if (enabled && (preview == null || preview.Mode == RepeatMode.Off))
                throw new InvalidOperationException("Select Continuous or Repeat once to audition a loop.");
            if (enabled) preview!.Validate(audio.Frames);
            audition = enabled ? new LoopAudition(preview!, audio.Rate, LoopCrossfade.FromPreview(audio, preview!)) : null;
        }
    }

    public void Seek(int frame)
    {
        lock (gate)
        {
            audition = null;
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
            crossfade = LoopCrossfade.FromPreview(audio, value);
            repeated = false;
            if (audition != null)
                audition = value.Mode == RepeatMode.Off ? null : new LoopAudition(value, audio.Rate, crossfade);
        }
    }

    public int Read(Span<byte> output)
    {
        lock (gate)
        {
            if (audition != null) return audition.Read(audio, output, fades, linearGain);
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
                bool blend = repeat && (region!.Mode == RepeatMode.Continuous || !repeated);
                int end = region is { Mode: RepeatMode.Continuous } ? region.End : audio.Frames;
                audio.Render(output.Slice(written, bytes), position, end, fades, linearGain, blend ? crossfade : default);
                written += bytes;
                position += frames;
            }
            return written;
        }
    }
}

/// <summary>Plays two seconds on either side of a loop return. Short loops play intact.</summary>
internal sealed class LoopAudition(LoopRegion region, int rate, LoopCrossfade crossfade)
{
    private const int SideSeconds = 2;
    private static readonly AudioFades OuterEdges = new(5, 5);
    private readonly int side = SideSeconds * rate;
    private readonly int length = region.End - region.ReturnFrame;
    private int offset = region.End - region.ReturnFrame <= 2 * SideSeconds * rate
        ? Math.Max(0, region.End - region.ReturnFrame - SideSeconds * rate) : 0;
    private bool ShortLoop => length <= 2 * side;
    public int Frame => ShortLoop ? region.ReturnFrame + offset :
        offset < side ? region.End - side + offset : region.ReturnFrame + Math.Min(side, offset - side);

    public int Read(PreviewAudio audio, Span<byte> output, AudioFades fades, double linearGain)
    {
        int frames = output.Length / audio.FrameBytes;
        int audible = ShortLoop ? length : 2 * side;
        // A quarter-second of silence separates excerpts. Soften only the outer
        // edges, leaving the real seam at B exactly as it sounds during playback.
        int cycle = ShortLoop ? length : audible + rate / 4;
        int end = region.Mode == RepeatMode.Continuous ? region.End : audio.Frames;
        int remaining = frames;
        while (remaining > 0)
        {
            bool gap = offset >= audible;
            int stop = gap ? cycle : !ShortLoop && offset < side ? side : audible;
            int count = Math.Min(remaining, stop - offset);
            var block = output[..(count * audio.FrameBytes)];
            if (gap) block.Clear();
            else
            {
                audio.Render(block, Frame, end, fades, linearGain, crossfade);
                if (!ShortLoop) OuterEdges.Apply(block, offset, audible, rate, audio.Channels);
            }
            offset += count;
            if (offset == cycle) offset = 0;
            output = output[block.Length..];
            remaining -= count;
        }
        return frames * audio.FrameBytes;
    }
}

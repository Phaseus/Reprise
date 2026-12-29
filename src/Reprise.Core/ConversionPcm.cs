namespace Reprise.Core;

/// <summary>Interleaved, signed 16-bit little-endian PCM. All positions count complete channel frames.</summary>
internal static class ConversionPcm
{
    internal static long ExpectedFrames(ReplacementMetadata input, int rate, int channels)
    {
        if (input.Channels is < 1 or > 2 || channels is < 1 or > 2 ||
            input.SampleRateHz is < 8000 or > 192000 || rate is < 8000 or > 192000)
            throw new InvalidDataException("Conversion supports mono or stereo audio from 8 to 192 kHz.");
        decimal frames = (decimal)input.SampleCount * rate / input.SampleRateHz;
        if (frames < 1 || frames * channels * sizeof(short) > int.MaxValue)
            throw new InvalidDataException("Converted PCM must contain at least one frame and fit within 2 GiB.");
        return (long)Math.Round(frames, MidpointRounding.AwayFromZero);
    }

    internal static ReplacementMetadata Measure(long bytes, int rate, int channels, long expected, bool resampled)
    {
        int stride = channels * sizeof(short);
        long frames = bytes / stride;
        // A resampler may round the flushed tail up or down by one output frame.
        if (frames <= 0 || bytes % stride != 0 || Math.Abs(frames - expected) > (resampled ? 1 : 0))
            throw new InvalidDataException($"Decoded PCM has {bytes} bytes ({frames} frames). Expected {expected} complete frames.");
        return new("PCM16", channels, rate, frames, "Measured decoded PCM frames", 16);
    }

    internal static void WriteHeader(Stream wave, int channels, int rate, uint bytes)
    {
        int stride = channels * sizeof(short);
        using var writer = new BinaryWriter(wave, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(checked(36u + bytes));
        writer.Write("WAVEfmt "u8);
        writer.Write(16u);
        writer.Write((ushort)1); // linear PCM
        writer.Write((ushort)channels);
        writer.Write(rate);
        writer.Write(rate * stride);
        writer.Write((ushort)stride);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write(bytes);
    }

    internal static async Task<string> WritePartAsync(Stream pcm, string work, ReplacementMetadata format,
        PartPreview part, CancellationToken token, AudioFades fades = default, double linearGain = 1,
        LoopCrossfade crossfade = default)
    {
        int stride = format.Channels * sizeof(short);
        long frames = part.EndSampleExclusive - part.StartSample;
        if (frames <= 0 || part.StartSample * stride != pcm.Position || part.EndSampleExclusive > format.SampleCount)
            throw new InvalidDataException($"Noncontiguous or empty PCM range for {part.SourceId}.");

        string path = Path.Combine(work, $"{part.SourceId}.wav");
        uint bytes = checked((uint)(frames * stride));
        await using (var wave = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous))
        {
            WriteHeader(wave, format.Channels, format.SampleRateHz, bytes);

            byte[] buffer = new byte[65536];
            long remaining = bytes;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, buffer.Length);
                long position = pcm.Position / stride;
                await pcm.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                crossfade.Apply(buffer.AsSpan(0, count), position, format.Channels);
                fades.Apply(buffer.AsSpan(0, count), position, format.SampleCount, format.SampleRateHz, format.Channels, linearGain);
                await wave.WriteAsync(buffer.AsMemory(0, count), token);
                remaining -= count;
            }
        }
        var result = ReplacementAudioInspector.InspectFile(path, token);
        if (result.Metadata is not { } info || info.SampleCount != frames ||
            info.Channels != format.Channels || info.SampleRateHz != format.SampleRateHz || info.BitsPerSample != 16)
            throw new InvalidDataException($"Invalid intermediate WAV for {part.SourceId}. {result.Diagnostic?.Message}");
        return path;
    }
}

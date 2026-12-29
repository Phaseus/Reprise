using System.Runtime.InteropServices;

namespace Reprise.Core;

/// <summary>
/// Blends the last frames before B into the audio immediately preceding the return.
/// Keeping B and the return fixed preserves the intro split, loop length and first pass.
/// </summary>
internal readonly struct LoopCrossfade
{
    private readonly int end;
    private readonly int length;
    private readonly int lead;
    private readonly ReadOnlyMemory<byte> source;

    private LoopCrossfade(int end, int length, int returnFrame, ReadOnlyMemory<byte> source)
    {
        this.end = end;
        this.length = length;
        lead = Math.Min(returnFrame, length);
        this.source = source;
    }

    public static LoopCrossfade FromPreview(PreviewAudio audio, LoopRegion loop)
    {
        int frames = loop.CrossfadeFrames(audio.Rate);
        if (frames == 0) return default;
        int start = Math.Max(0, loop.ReturnFrame - frames);
        return new(loop.End, frames, loop.ReturnFrame, audio.Pcm.AsMemory(start * audio.FrameBytes, frames * audio.FrameBytes));
    }

    // The export stream is already resampled. Read at most 250 ms once, before splitting it into WEMs.
    public static async Task<LoopCrossfade> FromDecodedAsync(Stream input, ReplacementMetadata pcm, LoopRegion? loop,
        long? split, CancellationToken token)
    {
        if (loop == null || loop.CrossfadeMs == 0) return default;
        if (split == null) throw new InvalidDataException("Loop crossfade requires a verified output boundary.");
        int returnFrame = loop.ReturnFrame == 0 ? 0 : checked((int)split.Value);
        var scaled = loop with { Start = returnFrame, End = checked((int)pcm.SampleCount) };
        scaled.Validate(scaled.End);
        int frames = scaled.CrossfadeFrames(pcm.SampleRateHz);
        if (frames == 0) return default;
        int stride = pcm.Channels * sizeof(short);
        var window = new byte[frames * stride];
        input.Position = Math.Max(0, returnFrame - frames) * (long)stride;
        await input.ReadExactlyAsync(window, token);
        input.Position = 0;
        return new(scaled.End, frames, returnFrame, window);
    }

    public void Apply(Span<byte> block, long position, int channels)
    {
        if (length == 0 || position >= end) return;
        int first = end - length;
        int last = (int)Math.Min(end, position + block.Length / (channels * sizeof(short)));
        if (last <= first) return;
        var samples = MemoryMarshal.Cast<byte, short>(block);
        var incoming = MemoryMarshal.Cast<byte, short>(source.Span);
        for (int frame = Math.Max(first, (int)position); frame < last; frame++)
        {
            int i = frame - first;
            // Reflect only the missing lead-in at file start (including full-song repeats).
            // The mirrored opening reaches frame zero without dropping or replaying a forward phrase.
            int index = lead - length + i;
            if (index < 0) index = -index - 1;
            int offset = (frame - (int)position) * channels;
            double t = i / (double)(length - 1);
            double mix = t * t * (3 - 2 * t); // Complementary smoothstep weights, unity sum.
            for (int c = 0; c < channels; c++)
            {
                short outgoing = samples[offset + c];
                samples[offset + c] = (short)Math.Round(outgoing + (incoming[index * channels + c] - outgoing) * mix);
            }
        }
    }
}

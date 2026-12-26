using System.Buffers.Binary;

namespace Reprise.Core;

/// <summary>Linear gain ramps on the whole song, in milliseconds. Zero disables a ramp.</summary>
public readonly record struct AudioFades(decimal InMs, decimal OutMs)
{
    internal void Validate()
    {
        if (InMs is < 0 or > 60000 || OutMs is < 0 or > 60000)
            throw new ArgumentOutOfRangeException(nameof(AudioFades), "Choose fade lengths between 0 and 60,000 ms.");
    }

    // The position is absolute in the decoded song, even across a split or a preview seek.
    internal void Apply(Span<byte> pcm, long position, long end, int rate, int channels)
    {
        if (this == default) return;
        long Frames(decimal ms) => Math.Min(end, (long)Math.Round(ms * rate / 1000, MidpointRounding.AwayFromZero));
        long fadeIn = Frames(InMs), fadeOut = Frames(OutMs);
        int stride = channels * sizeof(short);
        if (position >= fadeIn && position + pcm.Length / stride <= end - fadeOut) return;
        for (int offset = 0; offset < pcm.Length && position < end; offset += stride, position++)
        {
            double gain = 1;
            if (position < fadeIn) gain = (double)position / Math.Max(1, fadeIn - 1);
            if (position >= end - fadeOut) gain *= (double)(end - 1 - position) / Math.Max(1, fadeOut - 1);
            if (gain == 1) continue;
            for (int channel = 0; channel < channels; channel++)
            {
                var sample = pcm[(offset + channel * sizeof(short))..];
                short value = BinaryPrimitives.ReadInt16LittleEndian(sample);
                BinaryPrimitives.WriteInt16LittleEndian(sample, (short)Math.Round(value * gain));
            }
        }
    }
}

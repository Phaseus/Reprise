using System.Runtime.InteropServices;

namespace Reprise.Core;

public enum LoopAction { SnapStart, SnapEnd, Improve }

/// <summary>Local edits to raw PCM16 boundaries. All frame positions are per channel, B is exclusive.</summary>
public static class LoopAssistant
{
    public const int MaxRangeMs = 250;
    private const int GridSteps = 128;

    /// <summary>Worst channel's change in slope at the splice, as a fraction of full scale.
    /// This estimates a local discontinuity in the raw audio.</summary>
    public static double Discontinuity(PreviewAudio audio, LoopRegion loop)
    {
        Check(audio, loop);
        return Error(MemoryMarshal.Cast<byte, short>(audio.Pcm), audio.Channels, loop.ReturnFrame, loop.End);
    }

    /// <summary>Measure just the four frames touching the join with the current preview effects.</summary>
    public static double PreviewDiscontinuity(PreviewAudio audio, LoopRegion loop, AudioFades fades, VolumeMatch? match)
    {
        Check(audio, loop);
        fades.Validate();
        if (loop.End - loop.ReturnFrame < 2) return 0;
        var crossfade = LoopCrossfade.FromPreview(audio, loop);
        int end = loop.Mode == RepeatMode.Continuous ? loop.End : audio.Frames;
        double gain = match?.LinearGain ?? 1;
        int bytes = 2 * audio.FrameBytes;
        Span<byte> sides = stackalloc byte[bytes * 2];
        audio.Render(sides[..bytes], loop.ReturnFrame, end, fades, gain, default);
        audio.Render(sides[bytes..], loop.End - 2, end, fades, gain, crossfade);
        return Error(MemoryMarshal.Cast<byte, short>(sides), audio.Channels, 0, 4);
    }

    private static double Error(ReadOnlySpan<short> samples, int channels, int first, int end)
    {
        if (end - first <= 1) return 0;
        int worst = 0;
        for (int c = 0; c < channels; c++)
        {
            int left = (end - 1) * channels + c;
            int right = first * channels + c;
            int before = samples[left] - samples[left - channels];
            int jump = samples[right] - samples[left];
            int after = samples[right + channels] - samples[right];
            worst = Math.Max(worst, Math.Max(Math.Abs(jump - before), Math.Abs(after - jump)));
        }
        return worst / 32768d;
    }

    private static void Check(PreviewAudio audio, LoopRegion loop)
    {
        if (audio.Channels is < 1 or > 2 || audio.Rate is < 8000 or > 192000 ||
            audio.Pcm.Length % audio.FrameBytes != 0)
            throw new InvalidDataException("Choose complete mono or stereo PCM frames at 8–192 kHz.");
        loop.Validate(audio.Frames);
    }

    /// <summary>Returns null if no crossing was found, or the input when already at the best candidate.</summary>
    public static LoopRegion? Suggest(PreviewAudio audio, LoopRegion loop, LoopAction action, int rangeMs,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Check(audio, loop);
        if (rangeMs is < 1 or > MaxRangeMs) throw new ArgumentOutOfRangeException(nameof(rangeMs));
        int radius = rangeMs * audio.Rate / 1000;
        return action switch
        {
            LoopAction.SnapStart => Snap(audio, loop, true, radius, token),
            LoopAction.SnapEnd => Snap(audio, loop, false, radius, token),
            LoopAction.Improve => Improve(audio, loop, radius, token),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }

    private static LoopRegion? Snap(PreviewAudio audio, LoopRegion loop, bool start, int radius, CancellationToken token)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(audio.Pcm);
        int origin = start ? loop.Start : loop.End;
        int min = Math.Max(start ? 0 : loop.Start + 1, origin - radius);
        int max = Math.Min(start ? loop.End - 1 : audio.Frames, origin + radius);
        int best = -1;
        double bestCost = double.MaxValue;
        for (int frame = min; frame <= max; frame++)
        {
            if ((frame & 1023) == 0) token.ThrowIfCancellationRequested();
            bool crossing = false;
            int peak = 0;
            for (int c = 0; c < audio.Channels; c++)
            {
                // Prefer the retained side of the cut. No summing to mono, which could
                // mistake an out-of-phase stereo pair for silence.
                int index = frame * audio.Channels + c;
                int retained = start ? index : index - audio.Channels;
                int kept = pcm[retained];
                peak = Math.Max(peak, Math.Abs(kept));
                // A silent stereo channel by itself must not turn every frame
                // in the other channel into a zero crossing.
                crossing |= kept == 0 && (retained >= audio.Channels && pcm[retained - audio.Channels] != 0 ||
                    retained + audio.Channels < pcm.Length && pcm[retained + audio.Channels] != 0);
                crossing |= frame > 0 && frame < audio.Frames &&
                    pcm[index - audio.Channels] * pcm[index] < 0;
            }
            if (!crossing && peak != 0) continue;
            // Among nearby crossings prefer a quiet cut in both channels.
            double cost = Math.Abs(frame - origin) / (double)radius + peak / 32768d;
            if (cost >= bestCost) continue;
            best = frame;
            bestCost = cost;
        }
        return best < 0 ? null : loop.MovePoint(start, best, audio.Frames);
    }

    private static LoopRegion Improve(PreviewAudio audio, LoopRegion loop, int radius, CancellationToken token)
    {
        // Preserve the playlist route. If the repeat goes back to zero, A can
        // mark a physical intro split but moving it cannot improve this join.
        bool fixedStart = loop.ReturnFrame == 0;
        int length = loop.End - loop.ReturnFrame;
        if (length < 2) return loop;
        int minA = fixedStart ? loop.Start : Math.Max(1, loop.Start - radius);
        int maxA = fixedStart ? loop.Start : Math.Min(audio.Frames - 1, loop.Start + radius);
        int minB = Math.Max(1, loop.End - radius);
        int maxB = Math.Min(audio.Frames, loop.End + radius);
        int bestA = loop.Start, bestB = loop.End;
        double best = Discontinuity(audio, loop);
        if (best == 0) return loop;

        void Try(int a, int b)
        {
            int first = fixedStart ? 0 : a;
            // Never collapse a short selection into a one-sample "perfect" loop.
            if (a >= b || b - first < 2 || Math.Abs(b - first - length) > length / 2) return;
            double error = Error(MemoryMarshal.Cast<byte, short>(audio.Pcm), audio.Channels, first, b);
            // A full-radius move costs 0.5% of full scale. Avoid trading timing
            // for a barely measurable change in a quiet passage.
            double cost = error + .005 * (Math.Abs(a - loop.Start) + Math.Abs(b - loop.End)) / radius;
            if (cost >= best) return;
            (bestA, bestB, best) = (a, b, cost);
        }

        // A bounded two-dimensional search, followed by sample-accurate passes
        // with the opposite boundary fixed. Work stays linear at high sample rates.
        int stepA = 1 + (maxA - minA) / GridSteps, stepB = 1 + (maxB - minB) / GridSteps;
        for (int a = minA; a <= maxA; a += stepA)
        {
            token.ThrowIfCancellationRequested();
            for (int b = minB; b <= maxB; b += stepB) Try(a, b);
        }
        for (int b = minB; b <= maxB; b++)
        {
            if ((b & 1023) == 0) token.ThrowIfCancellationRequested();
            Try(loop.Start, b);
            Try(bestA, b);
        }
        for (int a = minA; a <= maxA; a++)
        {
            if ((a & 1023) == 0) token.ThrowIfCancellationRequested();
            Try(a, loop.End);
            Try(a, bestB);
        }
        return loop with { Start = bestA, End = bestB };
    }
}

using System.Runtime.InteropServices;

namespace Reprise.Core.Tests;

public sealed class LoopAssistantTests
{
    private static PreviewAudio Clip(short[] samples, int channels = 1, int rate = 8000) =>
        new(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), rate, channels, [], null);

    [Fact]
    public void SnapFindsRealCrossingsIncludingZerosAtBothEdges()
    {
        var audio = Clip([0, 5, 10, 10, -10, -20, -25, -10, 5, 10, 1, 0]);
        var loop = new LoopRegion("Test", 3, 9, RepeatMode.RepeatOnce);
        Assert.Equal(loop with { Start = 4 }, LoopAssistant.Suggest(audio, loop, LoopAction.SnapStart, 1));
        Assert.Equal(loop with { End = 8 }, LoopAssistant.Suggest(audio, loop, LoopAction.SnapEnd, 1));
        Assert.Equal(0, LoopAssistant.Suggest(audio, loop with { Start = 1 }, LoopAction.SnapStart, 1)!.Start);
        Assert.Equal(12, LoopAssistant.Suggest(audio, loop with { End = 11 }, LoopAction.SnapEnd, 1)!.End);
        Assert.Equal(3, loop.Start);
        Assert.Equal(9, loop.End);
    }

    [Fact]
    public void SnapStaysInsideRadiusAndCannotPassTheOppositeHandle()
    {
        short[] samples = Enumerable.Repeat((short)-1000, 64).ToArray();
        samples[25] = 0;
        var audio = Clip(samples);
        var loop = new LoopRegion("Test", 16, 40, RepeatMode.Continuous);
        Assert.Null(LoopAssistant.Suggest(audio, loop, LoopAction.SnapStart, 1));
        Assert.Equal(25, LoopAssistant.Suggest(audio, loop, LoopAction.SnapStart, 2)!.Start);
        Assert.Null(LoopAssistant.Suggest(audio, loop with { End = 25 }, LoopAction.SnapStart, 250));
        Assert.Null(LoopAssistant.Suggest(audio, loop with { Start = 26 }, LoopAction.SnapEnd, 250));
        Assert.Null(LoopAssistant.Suggest(Clip([500, -500, 500, -500], 2),
            loop with { Start = 0, End = 2 }, LoopAction.SnapStart, 20));
        Assert.Null(LoopAssistant.Suggest(Clip([0, 500, 0, 100, 0, 10], 2),
            loop with { Start = 0, End = 3 }, LoopAction.SnapStart, 20));
    }

    [Fact]
    public void QualityComparesSlopeOnBothChannelsAndUsesTheRealReturn()
    {
        var loop = new LoopRegion("Test", 2, 6, RepeatMode.Continuous);
        var audio = Clip([0, 17000, 0, -17000, 0, 3000, 0, 4000, 0, 1000, 0, 2000], 2);
        Assert.Equal(0, LoopAssistant.Discontinuity(audio, loop));
        Assert.True(LoopAssistant.Discontinuity(audio, loop with { RepeatFromStart = true }) > .5);
        Assert.True(LoopAssistant.Discontinuity(Clip([0, 0, 3000, 2000, 1000, 2000]), loop) > 0);
    }

    [Fact]
    public void ClickEstimateMatchesTheActualRenderedJoinWithAllEffects()
    {
        var audio = Clip([.. Enumerable.Repeat((short)5000, 16), .. Enumerable.Repeat((short)-10000, 16)]);
        var loop = new LoopRegion("Test", 8, 32, RepeatMode.Continuous) { CrossfadeMs = 1 };
        Assert.True(LoopAssistant.Discontinuity(audio, loop) > .4);
        Assert.True(LoopAssistant.PreviewDiscontinuity(audio, loop, default, null) < .05);
        var fades = new AudioFades(2, 1);
        var match = new VolumeMatch(-21, -15, -2);
        var cursor = new PreviewCursor(audio);
        cursor.SetFades(fades);
        cursor.SetVolumeMatch(match);
        cursor.SetRegion(loop);
        var rendered = Clip(Read(cursor, 32));
        Assert.Equal(LoopAssistant.Discontinuity(rendered, loop),
            LoopAssistant.PreviewDiscontinuity(audio, loop, fades, match));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImprovementKeepsTheRouteAndReducesTheRawDiscontinuity(bool fromStart)
    {
        short[] samples = Enumerable.Range(0, 96).Select(i => (short)((i % 16 - 8) * 2000)).ToArray();
        var audio = Clip(samples);
        var before = new LoopRegion("Test", 20, 54, RepeatMode.Continuous) { RepeatFromStart = fromStart };
        var after = LoopAssistant.Suggest(audio, before, LoopAction.Improve, 1)!;
        Assert.True(LoopAssistant.Discontinuity(audio, after) < LoopAssistant.Discontinuity(audio, before));
        Assert.Equal(fromStart, after.RepeatFromStart);
        if (fromStart) Assert.Equal(before.Start, after.Start);
        Assert.InRange(after.Start, 12, 28);
        Assert.InRange(after.End, 46, 62);
        Assert.Equal(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), audio.Pcm);
    }

    [Fact]
    public void StableLoopsDoNotDriftAndMalformedInputsFail()
    {
        var audio = Clip(new short[96000], 1, 192000);
        var loop = new LoopRegion("Test", 0, audio.Frames, RepeatMode.Continuous);
        Assert.Equal(loop, LoopAssistant.Suggest(audio, loop, LoopAction.Improve, 250));
        var tiny = loop with { End = 1 };
        Assert.Equal(tiny, LoopAssistant.Suggest(audio, tiny, LoopAction.Improve, 250));
        Assert.Throws<ArgumentOutOfRangeException>(() => LoopAssistant.Suggest(audio, loop, LoopAction.Improve, 251));
        Assert.Throws<ArgumentOutOfRangeException>(() => LoopAssistant.Suggest(audio, loop with { Start = -1 }, LoopAction.SnapEnd, 1));
        Assert.Throws<InvalidDataException>(() => LoopAssistant.Discontinuity(audio with { Pcm = [1] }, tiny));
        Assert.Throws<OperationCanceledException>(() => LoopAssistant.Suggest(audio, loop, LoopAction.Improve, 5, new(true)));
    }

    private static short[] Read(PreviewCursor cursor, int frames)
    {
        short[] output = new short[frames];
        var bytes = MemoryMarshal.AsBytes(output.AsSpan());
        Assert.Equal(bytes.Length, cursor.Read(bytes));
        return output;
    }

    [Fact]
    public void PreviewCanTryAChangeWithoutAlteringThePositionRegionOrRemainingRepeats()
    {
        var audio = Clip([1, 2, 3, 4, 5, 6, 7, 8]);
        var cursor = new PreviewCursor(audio);
        cursor.SetRegion(new("Original", 1, 3, RepeatMode.RepeatOnce));
        Assert.Equal<short>([1, 2, 3, 2], Read(cursor, 4));
        cursor.SetAudition(true, new("Suggestion", 4, 7, RepeatMode.Continuous));
        Assert.Equal<short>([5, 6, 7, 5], Read(cursor, 4));
        cursor.SetAudition(false);
        Assert.Equal(2, cursor.Position);
        Assert.Equal<short>([3, 4, 5, 6, 7, 8], Read(cursor, 6));
    }

    [Fact]
    public void CrossfadeReachesTheSampleBeforeAWithoutMovingEitherPointOrModifyingTheSource()
    {
        short[] samples = [.. Enumerable.Repeat((short)1000, 8), .. Enumerable.Repeat((short)-1000, 16), 6000];
        var audio = Clip(samples);
        var loop = new LoopRegion("Loop", 8, 24, RepeatMode.RepeatOnce) { CrossfadeMs = 1 };
        var cursor = new PreviewCursor(audio);
        cursor.SetRegion(loop);
        var first = Read(cursor, 18).Concat(Read(cursor, 6)).ToArray();
        Assert.Equal(samples[..17], first[..17]);
        Assert.True(first[17..].SequenceEqual(first[17..].Order()));
        Assert.Equal(1000, first[^1]);
        Assert.Equal(samples[8..], Read(cursor, 17)); // Final pass continues past B unblended.
        cursor.SetAudition(true);
        Assert.Equal(first[8..], Read(cursor, 16));
        cursor.SetAudition(false);
        cursor.SetRegion(loop with { Mode = RepeatMode.Off });
        cursor.Seek(0);
        Assert.Equal(samples, Read(cursor, samples.Length));
        Assert.Equal(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), audio.Pcm);
    }

    [Fact]
    public void FullRepeatMirrorsOnlyAbsentLeadInAndCapsShortBlends()
    {
        var audio = Clip([2000, 1000, 600, 500, -1000, -1000, -1000, -1000]);
        var loop = new LoopRegion("Short", 3, 8, RepeatMode.Continuous) { CrossfadeMs = 250, RepeatFromStart = true };
        Assert.Equal(4, loop.CrossfadeFrames(audio.Rate));
        var cursor = new PreviewCursor(audio);
        cursor.SetRegion(loop);
        var result = Read(cursor, 10);
        Assert.Equal<short>([2000, 1000, 600, 500, -1000], result[..5]);
        Assert.Equal<short>([2000, 2000, 1000], result[7..]);
        cursor.SetRegion(loop with { RepeatFromStart = false, Start = 1 });
        cursor.Seek(7);
        Assert.Equal<short>([2000, 1000], Read(cursor, 2));
        Assert.Equal(0, (loop with { End = 2, Start = 0 }).CrossfadeFrames(audio.Rate));
        var invalid = loop with { CrossfadeMs = 251 };
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.SetRegion(invalid));
        Assert.Throws<InvalidDataException>(() =>
            ModProject.ValidateSet([new SongEdit(1, null, "audio.wav", 1, [invalid], false, default)]));
    }
}

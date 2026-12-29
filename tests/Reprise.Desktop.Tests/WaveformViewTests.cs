using System.Runtime.InteropServices;
using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class WaveformViewTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(.37)]
    [InlineData(1)]
    public void ZoomPreservesPointerFrameAndClampsToClip(double anchor)
    {
        var full = new WaveformView(100_000_000, 0, 100_000_000);
        var close = full.Zoom(30, anchor, 44100);
        Assert.Equal(882, close.Length);
        Assert.InRange(Math.Abs(full.Frame(anchor) - close.Frame(anchor)), 0, 1);
        Assert.Equal(full, close.Zoom(-30, anchor, 44100));
        Assert.Equal(0, close.At(-200).Start);
        Assert.Equal(full.Total, close.At(int.MaxValue).End);
        Assert.Equal(close.Start, close.Frame(-1));
        Assert.Equal(close.End, close.Frame(2));
        Assert.Equal(close, close.Zoom(double.NaN, anchor, 44100));
        Assert.Equal(close, close.Zoom(1, anchor, 44100));
    }

    [Fact]
    public void DetailUsesBothChannelsAndTheVisibleFramesIncludingTheLastFrame()
    {
        short[] pcm = [200, 400, 0, 0, 0, short.MinValue, 16384, 16384];
        var clip = new PreviewAudio(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray(), 8000, 2, [.1f], null);
        var view = new WaveformView(4, 1, 3);
        float[] bars = view.Bars(clip, 100);
        Assert.Equal(3, bars.Length);
        Assert.Equal(0, bars[0]);
        Assert.InRange(bars[1], .70f, .71f);
        Assert.Equal(.5f, bars[2]);
        Assert.Equal(1, view.Frame(0));
        Assert.Equal(4, view.Frame(1));
        Assert.False(view.Contains(0));
        Assert.Equal(0, view.Reveal(0).Start);
        Assert.Equal(view, view.Reveal(3));
    }

    [Fact]
    public void OverviewFollowsPanningAndSupportsLargeFrameIndices()
    {
        var env = new float[10000];
        Array.Fill(env, 1, 5000, 5000);
        var clip = new PreviewAudio([], 48000, 1, env, null);
        var view = new WaveformView(80_000_000, 0, 40_000_000);
        Assert.All(view.Bars(clip, 160), value => Assert.Equal(0, value));
        Assert.All(view.At(view.End).Bars(clip, 160), value => Assert.Equal(1, value));
        var tiny = new WaveformView(3, 0, 3);
        Assert.Equal(tiny, tiny.Zoom(1, .5, 48000));
    }
}

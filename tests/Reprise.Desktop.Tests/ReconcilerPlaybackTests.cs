using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class ReconcilerPlaybackTests
{
    [Fact]
    public void SwitchingCandidatesResetsPositionAndRetainsOnlyPreviewVolume()
    {
        using var preview = new ReconcilerPlayback(46);
        MusicOption first = new(58, "a.pak", "a", 2000, null, true);
        var second = first with { Package = "b.pak" };
        var audio = new PreviewAudio(new byte[2 * 16000], 8000, 1, [], null);
        preview.Load(first, audio, Assert.Fail);
        Assert.Equal(46, preview.Volume);
        preview.Volume = 25;
        preview.Seek(8000);
        Assert.Equal("0:01 / 0:02", preview.Time);
        preview.Seek(int.MaxValue);
        Assert.Equal(audio.Frames, preview.Position);
        preview.Load(second, audio, Assert.Fail);
        Assert.Same(second, preview.Source);
        Assert.Equal(0, preview.Position);
        Assert.Equal(25, preview.Volume);
        preview.Stop();
        Assert.False(preview.Playing);
        Assert.Null(preview.Source);
        Assert.Equal(0, preview.Frames);
    }
}

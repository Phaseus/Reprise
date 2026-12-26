using static Reprise.Core.Tests.Fixture;
using static Reprise.Core.Tests.MusicFixture;

namespace Reprise.Core.Tests;

public sealed class MusicTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-Music-");

    public void Dispose() => directory.Delete(recursive: true);

    private BankReport Inspect(params byte[][] objects)
    {
        byte[] bank = [.. Header(), .. Objects(objects), .. Names()];
        string path = Path.Combine(directory.FullName, "music.bnk");
        File.WriteAllBytes(path, bank);
        using var readLock = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var report = SoundBankInspector.InspectFile(path, includeMusic: true);
        Assert.Equal(bank, File.ReadAllBytes(path));
        Assert.Single(report.BankNames);
        return report;
    }

    [Fact]
    public void FollowsForwardReferencesAndKeepsSeekDistinctFromPlay()
    {
        var report = Inspect(Event(20, 21), Action(), Action(seek: true), Switch(), Playlist(), Segment(), FullTrack());
        Assert.Empty(report.Diagnostics);
        var music = Assert.IsType<MusicHierarchy>(report.Music);
        var route = Assert.Single(music.Routes);
        Assert.Equal(100u, route.EventId);
        Assert.Equal(20u, route.ActionId);
        Assert.Equal(new RouteStep(30, 88, null), route.Steps[0]);
        Assert.Equal(new RouteStep(40, null, 401), route.Steps[1]);
        Assert.Equal(50u, route.SegmentId);
        Assert.Equal(123u, route.TrackId);
        Assert.Equal(57u, route.SourceId);
        Assert.Equal(Assert.Single(report.Clips).Offset, route.ClipOffset);
        Assert.Equal(0, route.ClipStartMs);
        Assert.Equal(1188.125, route.ClipEndMs);
        Assert.Equal(1200.25, route.SourceDurationMs);
        Assert.Equal(1188.125, route.SegmentDurationMs);
        Assert.Equal(1049.875, route.CueSpanMs);
        Assert.Equal(0.75f, music.Actions[1].Seek!.Value);
        Assert.True(music.Actions[1].Seek!.RelativeToDuration);
        Assert.Equal(-2, Assert.Single(music.Tracks).LookAheadMs);
        var tree = music.Nodes.Single(n => n.Switch != null);
        Assert.Equal(100u, tree.Switch!.GroupId);
        Assert.Equal(0.5f, Assert.Single(Assert.Single(tree.Curves).Points).To);
        var playlist = music.Nodes.Single(n => n.Kind == "Playlist");
        Assert.Equal(3, playlist.Playlist[1].Loop);
        var rule = Assert.Single(playlist.Rules);
        Assert.Equal("ExitMarker", rule.SyncName);
        Assert.Equal(-30, rule.FadeOut.OffsetMs);
        Assert.Equal(250, rule.FadeIn.DurationMs);
        Assert.True(rule.PlayPostExit);
        Assert.False(rule.PlayPreEntry);
        Assert.Equal(uint.MaxValue, Assert.Single(rule.SourceIds));
        var timing = music.Nodes.Single(n => n.Timing != null).Timing!;
        Assert.Equal("out", timing.Markers[1].Name);
        Assert.Equal(50.125, timing.EntryCandidateMs);
        Assert.Equal(1100, timing.ExitCandidateMs);
    }

    [Fact]
    public void SharedSegmentCanBeReachedTwiceWithoutInventingMissingCues()
    {
        var report = Inspect(FullTrack(), Segment(count: 0, parent: 0), Action(50), Event(20, 20));
        Assert.Empty(report.Diagnostics);
        Assert.Equal(2, report.Music!.Routes.Count);
        Assert.All(report.Music.Routes, route => Assert.Null(route.CueSpanMs));
    }

    [Fact]
    public void VariableLengthEventCountUsesHighGroupsFirst()
    {
        var report = Inspect(Event(Enumerable.Repeat(20u, 130).ToArray()), Action(50), Segment(), FullTrack());
        Assert.Equal(130, report.Music!.Routes.Count);
    }

    [Fact]
    public void InvalidCountsCannotCrossObjects()
    {
        var report = Inspect(Item(4, 1, [0x81, 0]), Item(4, 2, [255, 255, 255, 255, 127]),
            Segment(count: uint.MaxValue), Playlist(uint.MaxValue), FullTrack(automationIndex: 1), Event());
        Assert.Equal(5, report.Diagnostics.Count(d => d.Severity == Severity.Error));
        Assert.All(report.Diagnostics, d => Assert.Equal("HIRC", d.Chunk));
        Assert.Single(report.Music!.Events);
        Assert.Empty(report.Music.Nodes);
        Assert.Empty(report.Music.Tracks);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(100, double.PositiveInfinity)]
    [InlineData(100, 101)]
    [InlineData(100, 40)]
    public void RejectsInvalidSegmentTiming(double duration, double exit)
    {
        var report = Inspect(Segment(duration, exit), Event());
        Assert.True(report.HasErrors);
        Assert.Empty(report.Music!.Nodes);
        Assert.Single(report.Music.Events);
    }

    [Fact]
    public void MalformedMarkerAndTreeCannotConsumeFollowingEvent()
    {
        var report = Inspect(Segment(terminate: false), Switch(index: 2), Switch(size: uint.MaxValue), Event());
        Assert.Equal(3, report.Diagnostics.Count(d => d.Severity == Severity.Error));
        Assert.Empty(report.Music!.Nodes);
        Assert.Single(report.Music.Events);
    }

    [Fact]
    public void UnsupportedVariantsAreSkippedAtTheirOwnBoundaries()
    {
        var report = Inspect(Switch(depth: 2), Playlist(transitionObject: true), Item(3, 90, [0, 0]), Event());
        Assert.False(report.HasErrors);
        Assert.Empty(report.Music!.Nodes);
        Assert.Single(report.Music.Events);
        Assert.Equal(3, report.Diagnostics.Count);
    }

    [Fact]
    public void UnresolvedAndAmbiguousIdsDoNotCreateRoutes()
    {
        var report = Inspect(Event(20, 99), Action(), Switch(target: 888), Playlist(), Segment(), FullTrack(), FullTrack());
        Assert.Empty(report.Music!.Routes);
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("888"));
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("99"));
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("Ambiguous"));
    }

    [Fact]
    public void SelfReferencingSwitchStopsAtCycle()
    {
        var report = Inspect(Event(20), Action(), Switch(child: 30, target: 30));
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("Cycle"));
        Assert.Empty(report.Music!.Routes);
    }

    [Fact]
    public void UnsupportedBankDoesNotOptIntoMusicByResemblance()
    {
        string path = Path.Combine(directory.FullName, "other.bnk");
        File.WriteAllBytes(path, [.. Header(146), .. Objects(Segment())]);
        var unsupported = SoundBankInspector.InspectFile(path, includeMusic: true);
        Assert.True(unsupported.HasErrors);
        Assert.Null(unsupported.Music);
        File.WriteAllBytes(path, [.. Header(), .. Objects(FullTrack())]);
        Assert.Null(SoundBankInspector.InspectFile(path).Music);
    }

    [Fact]
    public void RepeatedActionExpansionIsLimited()
    {
        var report = Inspect(Event(Enumerable.Repeat(20u, 10001).ToArray()), Action(50), Segment(), FullTrack());
        Assert.True(report.HasErrors);
        Assert.Equal(10000, report.Music!.Routes.Count);
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("traversal limit"));
    }

    [Fact]
    public void AmbiguousPlayableTargetCannotSelectMusicByAccident()
    {
        var report = Inspect(Event(20), Action(50), Item(2, 50), Segment(), FullTrack());
        Assert.Empty(report.Music!.Routes);
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("Ambiguous"));
    }

    [Fact]
    public void EveryTruncatedNodeIsConfinedToItsObject()
    {
        foreach (var item in new[] { Switch(), Playlist(), Segment(), FullTrack(), Action(), Action(seek: true) })
        {
            for (int length = 9; length < item.Length; length++)
            {
                byte[] truncated = Item(item[0], 75, item[9..length]);
                var report = Inspect(truncated, Event());
                Assert.True(report.HasErrors, $"Accepted type {item[0]} length {length}");
                Assert.Single(report.Music!.Events);
                Assert.Empty(report.Music.Nodes);
            }
        }
    }
}

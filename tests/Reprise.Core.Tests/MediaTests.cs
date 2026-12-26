using static Reprise.Core.Tests.Fixture;
using static Reprise.Core.Tests.MusicFixture;
using static Reprise.Core.Tests.WemFixture;

namespace Reprise.Core.Tests;

public sealed class MediaTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-Media-");
    public void Dispose() => directory.Delete(recursive: true);

    private string Write(string name, byte[] bytes)
    {
        string path = Path.GetFullPath(name, directory.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string Bank(byte streamType = 2, uint memorySize = 0, byte[]? embedded = null,
        string name = "music.bnk")
    {
        byte[] chunks = embedded == null ? [] :
            [.. Index(1, (uint)embedded.Length), .. Chunk("DATA", [0, .. embedded])];
        return Write(name, [.. Header(), .. chunks, .. Objects(Event(20, 20), Action(50),
            Segment(parent: 0), FullTrack(streamType: streamType, memorySize: memorySize))]);
    }

    [Fact]
    public async Task ExternalRootMatchesSharedSourceOnceAndComparesOriginalDuration()
    {
        var path = Bank(name: "banks/events/music.bnk");
        byte[] original = Riff(Format(), Data());
        string wem = Write("assets/audio/57.WEM", original);
        Write("assets/label.wem", original);
        var local = await MediaInspector.InspectAsync(path).SingleAsync();
        Assert.Equal(MediaStatus.Missing, local.MediaAnalysis!.Comparisons[0].Status);

        using var readLock = File.Open(wem, FileMode.Open, FileAccess.Read, FileShare.Read);
        var report = await MediaInspector.InspectAsync(path, Path.Combine(directory.FullName, "assets")).SingleAsync();
        var media = report.MediaAnalysis!;
        Assert.False(report.HasErrors);
        Assert.Equal(2, media.DiscoveredFiles);
        Assert.Equal(1, media.NonNumericFiles);
        Assert.Equal(wem, Assert.Single(media.Lookups).Selected!.Path);
        Assert.Equal(2, media.MatchedRoutes);
        Assert.Equal(0, media.UnresolvedRoutes);
        Assert.All(media.Comparisons, c =>
        {
            Assert.Equal(0, c.DurationDeltaMs);
            Assert.True(c.CodecMatches);
            Assert.Null(c.SizeMatches);
            Assert.Equal(57u, report.Music!.Routes[c.RouteIndex].SourceId);
        });
        Assert.Equal(original, File.ReadAllBytes(wem));
    }

    [Fact]
    public async Task DuplicateNumericNamesAreAmbiguousEvenWhenBytesMatch()
    {
        string path = Bank();
        Write("en/57.wem", Pcm());
        Write("jp/057.wem", Pcm());
        var report = await MediaInspector.InspectAsync(path).SingleAsync();
        var lookup = Assert.Single(report.MediaAnalysis!.Lookups);
        Assert.Equal(2, lookup.Files.Count);
        Assert.Null(lookup.Selected);
        Assert.All(report.MediaAnalysis.Comparisons, c => Assert.Equal(MediaStatus.Ambiguous, c.Status));
    }

    [Fact]
    public async Task SeparatesDurationSizeAndCodecMismatches()
    {
        string path = Bank(streamType: 0, memorySize: 5000);
        Write("57.wem", Riff(Format(4802), Data()));
        var report = await MediaInspector.InspectAsync(path).SingleAsync();
        var result = report.MediaAnalysis!.Comparisons[0];
        Assert.Equal(MediaStatus.Mismatch, result.Status);
        Assert.Equal(0.25, result.DurationDeltaMs);
        Assert.False(result.SizeMatches);
        Assert.True(result.CodecMatches);
        Write("57.wem", Pcm());
        var different = await MediaInspector.InspectAsync(path).SingleAsync();
        Assert.False(different.MediaAnalysis!.Comparisons[0].CodecMatches);
    }

    [Fact]
    public async Task EmbeddedRangeIsBoundedAndAmbiguousWithLooseFile()
    {
        byte[] wem = Riff(Format(), Data());
        string bank = Bank(0, (uint)wem.Length, wem);
        var before = File.ReadAllBytes(bank);
        var report = await MediaInspector.InspectAsync(bank).SingleAsync();
        var match = Assert.Single(report.MediaAnalysis!.Lookups);
        Assert.Equal(Assert.Single(report.Media).FileOffset, match.Selected!.Offset);
        Assert.Equal(2, report.MediaAnalysis.MatchedRoutes);
        Assert.True(report.MediaAnalysis.Comparisons[0].SizeMatches);
        Assert.Equal(before, File.ReadAllBytes(bank));
        Write("57.wem", wem);
        var both = await MediaInspector.InspectAsync(bank).SingleAsync();
        Assert.Equal(MediaStatus.Ambiguous, both.MediaAnalysis!.Comparisons[0].Status);
    }

    [Fact]
    public async Task PrefetchIsNotACompleteWemAndUnknownModesStayUnresolved()
    {
        string bank = Bank(1, 2, [1, 2]);
        Write("57.wem", Riff(Format(), Data()));
        var report = await MediaInspector.InspectAsync(bank).SingleAsync();
        Assert.Equal(2, report.MediaAnalysis!.MatchedRoutes);
        Assert.Null(report.MediaAnalysis.Comparisons[0].SizeMatches);
        var unknown = await MediaInspector.InspectAsync(Bank(99)).SingleAsync();
        Assert.Equal(MediaStatus.Unsupported, unknown.MediaAnalysis!.Comparisons[0].Status);
    }

    [Fact]
    public async Task TruncatedEmbeddedMediaCannotBorrowBytesFromHierarchy()
    {
        string path = Bank(0, embedded: Riff(Format(), Data())[..^1]);
        var report = await MediaInspector.InspectAsync(path).SingleAsync();
        Assert.True(report.HasErrors);
        Assert.Equal(MediaStatus.Invalid, report.MediaAnalysis!.Comparisons[0].Status);
        Assert.Equal(2, report.Music!.Routes.Count);
    }

    [Fact]
    public async Task BrokenFileDoesNotHideOtherBanksAndCancellationPropagates()
    {
        Bank();
        Bank(name: "sub/another.bnk");
        Write("57.wem", []);
        var reports = await MediaInspector.InspectAsync(directory.FullName).ToListAsync();
        Assert.Equal(2, reports.Count);
        Assert.All(reports, report =>
        {
            Assert.True(report.HasErrors);
            Assert.Equal(MediaStatus.Invalid, report.MediaAnalysis!.Comparisons[0].Status);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await MediaInspector.InspectAsync(directory.FullName, cancellationToken: new(true)).ToListAsync());
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () =>
            await MediaInspector.InspectAsync(directory.FullName, Path.Combine(directory.FullName, "absent")).ToListAsync());
    }
}

using static Reprise.Core.Tests.Fixture;

namespace Reprise.Core.Tests;

public sealed class InspectorTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-");

    public void Dispose() => directory.Delete(recursive: true);

    private string Write(byte[] bytes, string name = "test.bnk")
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private BankReport Inspect(byte[] bytes)
    {
        string path = Write(bytes);
        var lastWrite = File.GetLastWriteTimeUtc(path);
        var report = SoundBankInspector.InspectFile(path);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(path));
        return report;
    }

    [Fact]
    public void ReadsPaddedHeaderIndexAndNamesWithExactEndRange()
    {
        byte[] bank = [.. Header(padding: 8), .. Index(), .. Chunk("DATA", [0, 1, 2, 3]), .. Names()];
        var report = Inspect(bank);
        Assert.Empty(report.Diagnostics);
        Assert.Equal("test.bnk", report.FileName);
        Assert.Equal(bank.Length, report.FileSize);
        Assert.Equal(145u, report.Version);
        Assert.Equal(0xCAFE_F00Du, report.BankId);
        Assert.Equal(new BankChunk("DIDX", 56, 12, true), report.Chunks[1]);
        Assert.Equal(new MediaEntry(57, 1, 3, 85), Assert.Single(report.Media));
        Assert.Equal(new BankName(99, "Bnk"), Assert.Single(report.BankNames));
    }

    [Fact]
    public void FindsDataEvenWhenItPrecedesIndex()
    {
        var report = Inspect([.. Header(), .. Chunk("DATA", [1, 2, 3, 4]), .. Index()]);
        Assert.Equal(57, Assert.Single(report.Media).FileOffset);
        Assert.Empty(report.Diagnostics);
    }

    [Fact]
    public void DistinguishesMusicFromEventsAndReadsStreamedClipWithoutData()
    {
        var report = Inspect([.. Header(), .. Objects(Item(4, 1), Item(10, 2), Track(), Item(12, 3), Item(13, 4))]);
        Assert.Empty(report.Diagnostics);
        Assert.Equal(new uint[] { 2, 123, 3, 4 }, report.Objects.Where(o => o.IsMusic).Select(o => o.ObjectId));
        Assert.Equal("Event", report.Objects[0].TypeName);
        var source = Assert.Single(report.Sources);
        Assert.Equal(2, source.StreamType);
        Assert.Equal(57u, source.SourceId);
        var clip = Assert.Single(report.Clips);
        Assert.Equal(123u, clip.TrackId);
        Assert.Equal(-12.125, clip.PlayAtMs);
        Assert.Equal(12.125, clip.BeginTrimMs);
        Assert.Equal(1200.25, clip.SourceDurationMs);
        Assert.Empty(report.Media);
    }

    [Fact]
    public void UnknownChunksAndObjectsDoNotDesynchronizeFollowingRecords()
    {
        var report = Inspect([.. Header(), .. Chunk("TEST", [1, 2, 3]), .. Objects(Item(255, 4, [7]), Item(10, 5))]);
        Assert.False(report.HasErrors);
        Assert.False(report.Chunks[1].Recognized);
        Assert.Null(report.Objects[0].TypeName);
        Assert.Equal(5u, report.Objects[1].ObjectId);
        Assert.Equal(2, report.Diagnostics.Count);
        Assert.All(report.Diagnostics, d => Assert.NotNull(d.Offset));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(144u)]
    [InlineData(146u)]
    [InlineData(uint.MaxValue)]
    public void UnsupportedVersionDoesNotBorrowFieldLayouts(uint version)
    {
        var report = Inspect([.. Header(version), .. Objects(Track()), .. Names()]);
        Assert.True(report.HasErrors);
        Assert.Equal(version, report.Version);
        Assert.Null(report.BankId);
        Assert.Equal(3, report.Chunks.Count);
        Assert.Empty(report.Objects);
        Assert.Empty(report.BankNames);
        Assert.Contains("Unsupported version", Assert.Single(report.Diagnostics).Message);
    }

    [Fact]
    public void RejectsEmptyMissingAndShortHeaders()
    {
        Assert.True(Inspect([]).HasErrors);
        Assert.True(Inspect(Objects()).HasErrors);
        Assert.True(Inspect(Chunk("BKHD", [145, 0, 0, 0])).HasErrors);
        Assert.True(Inspect([.. Header(), .. Header()]).HasErrors);
        Assert.True(Inspect(Chunk("BKHD", [], uint.MaxValue)).HasErrors);
    }

    [Fact]
    public void BigEndianHeaderIsNotDecodedAsLittleEndian()
    {
        byte[] bank = Header();
        Array.Reverse(bank, 4, 4);
        Array.Reverse(bank, 8, 4);
        var report = Inspect(bank);
        Assert.True(report.HasErrors);
        Assert.Null(report.BankId);
        Assert.Null(report.Version);
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("byte order"));
    }

    [Fact]
    public void EveryIncompleteChunkPrefixProducesAnError()
    {
        byte[] bank = [.. Header(), .. Objects(Track(), Item(10, 5))];
        for (int length = 0; length < bank.Length; length++)
        {
            if (length == 48) // complete header-only bank
                continue;
            var report = Inspect(bank[..length]);
            Assert.True(report.HasErrors, $"Accepted prefix length {length}");
        }
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(2u, 3u)]
    [InlineData(uint.MaxValue, 2u)]
    [InlineData(2u, uint.MaxValue)]
    public void RejectsInvalidMediaWithoutPublishingAbsoluteOffset(uint start, uint size)
    {
        var report = Inspect([.. Header(), .. Index(start, size), .. Chunk("DATA", [1, 2, 3, 4])]);
        Assert.True(report.HasErrors);
        Assert.Null(Assert.Single(report.Media).FileOffset);
        Assert.Equal(56, Assert.Single(report.Diagnostics).Offset);
    }

    [Fact]
    public void MissingAmbiguousOrIncompleteMediaTablesHaveDiagnostics()
    {
        byte[] data = Chunk("DATA", [1, 2, 3, 4]);
        Assert.True(Inspect([.. Header(), .. Index()]).HasErrors);
        Assert.True(Inspect([.. Header(), .. Chunk("DIDX", [1])]).HasErrors);
        var duplicate = Inspect([.. Header(), .. Index(), .. data, .. data]);
        Assert.True(duplicate.HasErrors);
        Assert.Null(Assert.Single(duplicate.Media).FileOffset);
        Assert.Equal(Severity.Warning, Assert.Single(Inspect([.. Header(), .. data]).Diagnostics).Severity);
    }

    [Fact]
    public void MissingTrackSourceWarnsWithoutClaimingMissingExternalFile()
    {
        var report = Inspect([.. Header(), .. Objects(Track(clipSource: 777))]);
        Assert.False(report.HasErrors);
        Assert.Contains("777", Assert.Single(report.Diagnostics).Message);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(3u)]
    [InlineData(5u)]
    [InlineData(uint.MaxValue)]
    public void InvalidObjectSizesCannotConsumeTheNextChunk(uint size)
    {
        var report = Inspect([.. Header(), .. Objects(Item(4, 1, length: size)), .. Names()]);
        Assert.True(report.HasErrors);
        Assert.Empty(report.Objects);
        Assert.Single(report.BankNames);
        Assert.Equal("HIRC", Assert.Single(report.Diagnostics).Chunk);
    }

    [Fact]
    public void RejectsCountsAndNamesOutsideTheirContainingChunks()
    {
        byte[] impossible = [255, 255, 255, 255];
        Assert.True(Inspect([.. Header(), .. Chunk("HIRC", impossible)]).HasErrors);
        Assert.True(Inspect([.. Header(), .. Chunk("STID", [1, 0, 0, 0, .. impossible])]).HasErrors);
        Assert.True(Inspect([.. Header(), .. Names(4), .. Objects()]).HasErrors);
        Assert.True(Inspect([.. Header(), .. Objects(Item(11, 1, [0, .. impossible]))]).HasErrors);
        Assert.True(Inspect([.. Header(), .. Objects(Item(11, 2, [0, 0, 0, 0, 0, .. impossible]))]).HasErrors);
    }

    [Fact]
    public void HandlesUnsupportedPluginsAndNonFiniteTimesLocally()
    {
        var report = Inspect([.. Header(), .. Objects(Track(plugin: 2), Track(duration: double.NaN), Item(4, 7))]);
        Assert.True(report.HasErrors);
        Assert.Equal(7u, report.Objects.Last().ObjectId);
        Assert.Empty(report.Clips);
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("plug-in"));
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("Non-finite"));
    }

    [Fact]
    public void RecordBudgetRejectsLargePlausibleCountBeforeAllocatingRecords()
    {
        byte[] bytes = [.. Header(), .. Chunk("HIRC", Bytes(w => w.Write(250001u)), 4 + 250001 * 9)];
        string path = Write(bytes);
        using (var stream = File.OpenWrite(path))
            stream.SetLength(bytes.Length + 250001 * 9);
        var report = SoundBankInspector.InspectFile(path);
        Assert.Empty(report.Objects);
        Assert.Contains("record limit", Assert.Single(report.Diagnostics).Message);
    }

    [Fact]
    public async Task RecursesCaseInsensitivelyAndContinuesAfterBadBank()
    {
        var sub = directory.CreateSubdirectory("nested");
        string original = Write(Header(), "first.BNK");
        string other = Write([1, 2], "broken.bnk");
        Write([], "skip.wem");
        File.WriteAllBytes(Path.Combine(sub.FullName, "second.bnk"), Header());
        using var readLock = File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read);
        var reports = await SoundBankInspector.InspectAsync(directory.FullName).ToListAsync();
        Assert.Equal(3, reports.Count);
        Assert.Equal(other, Assert.Single(reports, r => r.HasErrors).Path);
        Assert.Equal(Header(), File.ReadAllBytes(original));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(other));
    }

    [Fact]
    public async Task EmptyDirectoryMissingFileAndCancellationAreExplicit()
    {
        Assert.True((await SoundBankInspector.InspectAsync(directory.FullName).SingleAsync()).HasErrors);
        Assert.True(SoundBankInspector.InspectFile(Path.Combine(directory.FullName, "missing.bnk")).HasErrors);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await SoundBankInspector.InspectAsync(directory.FullName, cancellation.Token).ToListAsync());
    }
}

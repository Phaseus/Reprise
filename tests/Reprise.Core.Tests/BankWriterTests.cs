using System.Security.Cryptography;
using static Reprise.Core.Tests.Fixture;
using static Reprise.Core.Tests.MusicFixture;

namespace Reprise.Core.Tests;

public sealed class BankWriterTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Writer-");
    private string Bank => Path.Combine(root.FullName, "input.bnk");
    private string Song => Path.Combine(root.FullName, "song.wav");
    private string Output => Path.Combine(root.FullName, "output.bnk");

    public BankWriterTests()
    {
        File.WriteAllBytes(Bank, Pair());
        WriteAudio(48000);
    }

    public void Dispose() => root.Delete(recursive: true);

    private void WriteAudio(int frames) =>
        File.WriteAllBytes(Song, WemFixture.Pcm(length: frames * 4));

    private BankPatchRequest Request(bool full = false) => new(Bank, 58, Song, Output, 57, full);

    private void AssertNoStaging() => Assert.Empty(root.GetFiles("*.tmp", SearchOption.AllDirectories));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DryRunAndCopyAgreeAndUnrelatedDataIsByteIdentical(bool full)
    {
        byte[] pair = Pair();
        byte[] unknown = Chunk("XTRA", [64, 1, 5, 7]);
        byte[] original = [.. pair[..48], .. unknown, .. pair[48..]];
        File.WriteAllBytes(Bank, original);
        byte[] song = File.ReadAllBytes(Song);
        using var inputLock = File.Open(Bank, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var audioLock = File.Open(Song, FileMode.Open, FileAccess.Read, FileShare.Read);
        var request = Request(full);
        var plan = await SoundBankWriter.PatchAsync(request with { OutputPath = null });
        Assert.True(plan.DryRun);
        Assert.False(File.Exists(Output));
        AssertNoStaging();

        var actual = await SoundBankWriter.PatchAsync(request);
        byte[] copy = File.ReadAllBytes(Output);
        Assert.False(actual.DryRun);
        Assert.Equal(original.Length, copy.Length);
        Assert.Equal(full ? 5 : 3, actual.Edits.Count);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), actual.SourceSha256);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(copy)), plan.ExpectedSha256);
        Assert.Equal(plan.ExpectedSha256, actual.ExpectedSha256);
        Assert.Equal(plan.Edits, actual.Edits);
        Assert.Equal(original, File.ReadAllBytes(Bank));
        Assert.Equal(song, File.ReadAllBytes(Song));
        AssertNoStaging();

        var parsed = SoundBankInspector.InspectFile(Output, includeMusic: true);
        Assert.False(parsed.HasErrors);
        var main = parsed.Music!.Routes.Single(r => r.SourceId == 58);
        Assert.Equal(899.875, main.SourceDurationMs);
        Assert.Equal(899.875, main.SegmentDurationMs);
        Assert.Equal(899.875, main.CueSpanMs);
        Assert.Equal(100.125, parsed.Music.Routes.Single(r => r.SourceId == 57).SegmentDurationMs);
        var sequence = parsed.Music.Nodes.Single(n => n.Id == 40).Playlist;
        Assert.Equal(full ? new short[] { 0, 1, 1 } : new short[] { 1, 1, 0 }, sequence.Select(item => item.Loop));

        int changed = 0;
        for (int i = 0; i < copy.Length; i++)
        {
            if (copy[i] == original[i])
                continue;
            changed++;
            Assert.Contains(actual.Edits, e => i >= e.Offset && i < e.Offset + e.Width);
        }
        Assert.Equal(changed, actual.ChangedBytes);
    }

    [Fact]
    public async Task MatchingTimingMakesAnExactCopy()
    {
        WriteAudio(28806); // 100.125 + 500 ms at 48 kHz
        var report = await SoundBankWriter.PatchAsync(Request());
        Assert.Empty(report.Edits);
        Assert.Equal(0, report.ChangedBytes);
        Assert.Equal(report.SourceSha256, report.ExpectedSha256);
        Assert.Equal(File.ReadAllBytes(Bank), File.ReadAllBytes(Output));
    }

    [Fact]
    public async Task SingleSourceCanBeShortenedWithEditStraddlingCopyBuffer()
    {
        var report = SoundBankInspector.InspectFile(Bank, includeMusic: true);
        long durationOffset = report.Clips.Single(c => c.SourceId == 58).Offset + 36;
        int padding = checked((int)(65536 - durationOffset - 4 - 8));
        var original = Pair();
        File.WriteAllBytes(Bank, [.. original[..48], .. Chunk("JUNK", new byte[padding]), .. original[48..]]);
        WriteAudio(12000);
        var written = await SoundBankWriter.PatchAsync(Request() with { IntroId = null });
        var clipEdit = Assert.Single(written.Edits, e => e.Field == BankField.ClipSourceDurationMs);
        Assert.Equal(65532, clipEdit.Offset);
        Assert.Equal(250, clipEdit.After);
        Assert.Equal(3, written.Edits.Count);
        AssertNoStaging();
    }

    [Fact]
    public async Task RejectsSourceAliasesAndExistingOutputs()
    {
        var original = File.ReadAllBytes(Bank);
        var replacement = File.ReadAllBytes(Song);
        foreach (var path in new[] { Bank, Song, Path.Combine(root.FullName, ".", "input.bnk") })
            await Assert.ThrowsAsync<IOException>(() => SoundBankWriter.PatchAsync(Request() with { OutputPath = path }));
        File.WriteAllBytes(Output, [99, 11]);
        await Assert.ThrowsAsync<IOException>(() => SoundBankWriter.PatchAsync(Request()));
        Assert.Equal(new byte[] { 99, 11 }, File.ReadAllBytes(Output));
        Assert.Equal(original, File.ReadAllBytes(Bank));
        Assert.Equal(replacement, File.ReadAllBytes(Song));
        AssertNoStaging();
    }

    [Theory]
    [InlineData("Original")]
    [InlineData("Extracted")]
    [InlineData("ReplacementAudio")]
    public async Task RejectsProtectedDestinations(string folder)
    {
        string parent = root.CreateSubdirectory(folder).CreateSubdirectory("nested").FullName;
        var request = Request() with { OutputPath = Path.Combine(parent, "new.bnk") };
        await Assert.ThrowsAsync<IOException>(() => SoundBankWriter.PatchAsync(request));
        Assert.Empty(Directory.GetFiles(parent));
    }

    [Fact]
    public async Task RefusesBadInputAndUnsupportedAutomation()
    {
        foreach (var bytes in new[]
        {
            Header(), Header(144), Pair()[..^1], Pair(themeLoop: 1), Pair(seamless: false)
        })
        {
            File.WriteAllBytes(Bank, bytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request(true)));
            Assert.False(File.Exists(Output));
            Assert.Equal(bytes, File.ReadAllBytes(Bank));
        }

        File.WriteAllBytes(Bank, [.. Header(), .. Objects(Event(20), Action(50), Segment(parent: 0), FullTrack())]);
        var single = Request() with { SourceId = 57, IntroId = null };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(single));
        Assert.Contains("automation", error.Message);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SoundBankWriter.PatchAsync(single with { RepeatFullSong = true }));
        AssertNoStaging();
    }

    [Fact]
    public async Task RefusesRepeatedPlayAndPrefetchedSources()
    {
        File.WriteAllBytes(Bank, Pair(repeatedPlay: true));
        var shared = await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request()));
        Assert.Contains("exactly one resolved Play route", shared.Message);

        File.WriteAllBytes(Bank, Pair(streamType: 1));
        var prefetch = await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request()));
        Assert.Contains("prefetched", prefetch.Message);
        Assert.False(File.Exists(Output));
        AssertNoStaging();
    }

    [Fact]
    public async Task RefusesConflictingOriginalAndInvalidReplacement()
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "58.wem"), WemFixture.Pcm());
        await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request()));
        File.WriteAllBytes(Song, []);
        await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request()));
        Assert.False(File.Exists(Output));
        AssertNoStaging();
    }

    [Fact]
    public async Task VerificationDetectsWrongOriginalTruncationAndUnrelatedChanges()
    {
        byte[] original = Pair();
        var plan = await SoundBankWriter.PatchAsync(Request() with { OutputPath = null });
        var edits = plan.Edits;
        byte[] changed = original.ToArray();
        foreach (var edit in edits)
            edit.Encode(changed.AsSpan((int)edit.Offset), edit.After);
        changed[^1] ^= 1;
        using var input = new MemoryStream(original);
        using var corrupt = new MemoryStream(changed);
        using var truncated = new MemoryStream(changed[..^1]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SoundBankWriter.VerifyBytesAsync(input, corrupt, edits, default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SoundBankWriter.VerifyBytesAsync(input, truncated, edits, default));
        original[edits[0].Offset] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SoundBankWriter.VerifyBytesAsync(input, null, edits, default));
    }

    [Fact]
    public async Task ConcurrentExportsCannotReplaceTheFirstPublishedCopy()
    {
        async Task<BankPatchReport?> Attempt(bool full)
        {
            try
            {
                return await SoundBankWriter.PatchAsync(Request(full));
            }
            catch (IOException) when (File.Exists(Output))
            {
                return null;
            }
        }

        var reports = await Task.WhenAll(Attempt(true), Attempt(false));
        var published = Assert.Single(reports, report => report != null)!;
        Assert.Equal(published.ExpectedSha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Output))));
        AssertNoStaging();
    }

    [Fact]
    public async Task CancellationAndInvalidAudioLeaveNoOutput()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SoundBankWriter.PatchAsync(Request(), new CancellationToken(true)));
        WriteAudio(48);
        await Assert.ThrowsAsync<InvalidDataException>(() => SoundBankWriter.PatchAsync(Request()));
        Assert.False(File.Exists(Output));
        AssertNoStaging();
    }
}

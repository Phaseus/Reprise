using System.Security.Cryptography;
using System.Text;
using static Reprise.Core.Tests.WemFixture;

namespace Reprise.Core.Tests;

public sealed class PackageTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Pak-");
    private readonly string referenceHash;
    private string Set => Path.Combine(root.FullName, "converted");
    private string Bank => Path.Combine(Set, "mus.bnk");
    private string Original => Path.Combine(root.FullName, "original.bnk");
    private string Output => Path.Combine(root.FullName, "test.pak");
    private const string Mount = "../../../OmegaStrikers/Content/WwiseAudio/";

    public PackageTests()
    {
        Directory.CreateDirectory(Set);
        var baseline = MusicFixture.Pair();
        File.WriteAllBytes(Original, baseline);
        referenceHash = Convert.ToHexString(SHA256.HashData(baseline));
    }

    public void Dispose() => root.Delete(recursive: true);

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData(@"C:\outside")]
    [InlineData("NUL")]
    [InlineData("com1.txt")]
    [InlineData("invalid?")]
    [InlineData("bad.")]
    public void RejectsUnsafeModNames(string name) =>
        Assert.Throws<InvalidDataException>(() => OmegaStrikersPackage.ModPaths(root.FullName, name));

    [Fact]
    public void DistinctModNamesShareGameDirectoryWithoutReplacingExistingExports()
    {
        string directory = GameFolders.Output(root.FullName, "", "Omega Strikers");
        var first = OmegaStrikersPackage.ModPaths(directory, "My Mix");
        Assert.Equal(Path.Combine(directory, "OmegaStrikers-Windows_My Mix_P.pak"), first.Package);
        Directory.CreateDirectory(first.Folder);
        Assert.Throws<IOException>(() => OmegaStrikersPackage.ModPaths(directory, "My Mix"));
        var second = OmegaStrikersPackage.ModPaths(directory, "My Mix 2");
        File.WriteAllText(second.Package, "previous");
        Assert.Throws<IOException>(() => OmegaStrikersPackage.ModPaths(directory, "My Mix 2"));
        Assert.Equal("previous", File.ReadAllText(second.Package));
        Assert.True(Directory.Exists(first.Folder));
    }

    private async Task PrepareAsync(bool pair = true, bool full = false)
    {
        string wave = Path.Combine(root.FullName, "input.wav");
        File.WriteAllBytes(wave, Pcm(length: 48000 * 4));
        await SoundBankWriter.PatchAsync(new(Original, 58, wave, Bank, pair ? 57u : null, full));
        if (pair)
            File.WriteAllBytes(Path.Combine(Set, "57.wem"), Riff(Format(4806, 48000), Data()));
        File.WriteAllBytes(Path.Combine(Set, "58.wem"), Riff(Format(pair ? 43194 : 48000, 48000), Data()));
    }

    private Task<PackageReport> Create(string? output = null, CancellationToken token = default) =>
        OmegaStrikersPackage.CreateAsync(Set, Original, output ?? Output, referenceHash, token);

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ProducesDeterministicArchiveWithExactFiles(bool pair, bool full)
    {
        await PrepareAsync(pair, full);
        var before = Directory.GetFiles(Set).ToDictionary(p => p, File.ReadAllBytes);
        var report = await Create();
        var second = await Create(Path.Combine(root.FullName, "other.pak"));
        Assert.Equal(full, report.RepeatFullSong);
        Assert.Equal(pair ? 57u : (uint?)null, report.IntroId);
        Assert.Equal(58u, report.SourceId);
        Assert.Equal(pair ? 3 : 2, report.Files.Count);
        Assert.Equal(Mount + "Event/mus.bnk", report.Files[0].Path);
        Assert.Equal(Mount + "Media/58.wem", report.Files[^1].Path);
        byte[] bytes = File.ReadAllBytes(Output);
        Assert.Equal(bytes, File.ReadAllBytes(second.OutputPath));
        Assert.Equal(report.Sha256, Convert.ToHexString(SHA256.HashData(bytes)));
        Assert.Equal(0x5A6F12E1u, BitConverter.ToUInt32(bytes, bytes.Length - 44));
        Assert.Equal(3, BitConverter.ToInt32(bytes, bytes.Length - 40));
        int index = (int)BitConverter.ToInt64(bytes, bytes.Length - 36);
        Assert.Equal(Mount, Encoding.ASCII.GetString(bytes, index + 4, Mount.Length));
        int offset = 0;
        foreach (var entry in report.Files)
        {
            string path = Path.Combine(Set, Path.GetFileName(entry.Path));
            Assert.Equal(before[path], bytes.AsSpan(offset + 53, (int)entry.Size).ToArray());
            Assert.Equal(before[path], File.ReadAllBytes(path));
            offset += 53 + (int)entry.Size;
        }
        Assert.Equal(index, offset);
        Assert.Equal(referenceHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original))));
        await Assert.ThrowsAsync<IOException>(() => Create());
        Assert.Equal(bytes, File.ReadAllBytes(Output));
        Assert.Empty(root.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task RejectsWrongBankAndUnrelatedByteEdits()
    {
        await PrepareAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => OmegaStrikersPackage.CreateAsync(Set, Original, Output));
        byte[] changed = File.ReadAllBytes(Bank);
        changed[36] ^= 1; // Opaque BKHD byte, invisible to timing validation.
        File.WriteAllBytes(Bank, changed);
        await Assert.ThrowsAsync<InvalidDataException>(() => Create());
        Assert.False(File.Exists(Output));
    }

    [Theory]
    [InlineData("duration")]
    [InlineData("name")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("truncated")]
    public async Task RejectsInconsistentSets(string issue)
    {
        await PrepareAsync();
        string main = Path.Combine(Set, "58.wem");
        switch (issue)
        {
            case "duration": File.WriteAllBytes(main, Riff(Format(43193, 48000), Data())); break;
            case "name": File.Move(main, Path.Combine(Set, "0058.wem")); break;
            case "missing": File.Delete(main); break;
            case "extra": File.WriteAllText(Path.Combine(Set, "ignore.txt"), "unrelated"); break;
            case "truncated": File.WriteAllBytes(main, [0, 1, 2]); break;
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Create());
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task CannotWriteIntoGameSourcesOrConversionFolder()
    {
        await PrepareAsync();
        foreach (string parent in new[] { "Paks", "Original", "Extracted", "ReplacementAudio", "converted" })
        {
            string path = Path.Combine(root.CreateSubdirectory(parent).FullName, "new.pak");
            await Assert.ThrowsAsync<IOException>(() => Create(path));
            Assert.False(File.Exists(path));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => Create(Path.Combine(root.FullName, "other.zip")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(token: new CancellationToken(true)));
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task VerificationRejectsCorruptHeadersPayloadIndexFooterAndTruncation()
    {
        using var data = new MemoryStream(new byte[70000]);
        using var archive = new MemoryStream();
        PakV3.Input[] entries = [new("Media/57.wem", data)];
        await PakV3.WriteAsync(archive, Mount, entries, default);
        byte[] bytes = archive.ToArray();
        foreach (int position in new[] { 0, 8, 24, 28, 48, 49, 53, 69999, 70053, bytes.Length - 44, bytes.Length - 1 })
        {
            byte[] copy = bytes.ToArray();
            copy[position] ^= 1;
            using var corrupt = new MemoryStream(copy);
            await Assert.ThrowsAsync<InvalidDataException>(() => PakV3.VerifyAsync(corrupt, Mount, entries, default));
        }
        archive.SetLength(archive.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => PakV3.VerifyAsync(archive, Mount, entries, default));
    }

    [Theory]
    [InlineData("../outside.wem")]
    [InlineData("Media//file.wem")]
    [InlineData("C:/outside.wem")]
    [InlineData("Media/../../other")]
    public async Task RejectsUnsafeEntryNames(string path)
    {
        using var data = new MemoryStream([1]);
        using var archive = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PakV3.WriteAsync(archive, Mount, [new(path, data)], default));
        Assert.Equal(0, archive.Length);
    }
}

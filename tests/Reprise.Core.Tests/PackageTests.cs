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

    private async Task<string> SingleMod(uint id, int frames)
    {
        var folder = root.CreateSubdirectory($"{id}-{frames}").FullName;
        string wave = Path.Combine(root.FullName, $"{id}-{frames}.wav");
        File.WriteAllBytes(wave, Pcm(length: frames * 4));
        await SoundBankWriter.PatchAsync(new(Original, id, wave, Path.Combine(folder, "mus.bnk"), MediaRoot: folder));
        File.WriteAllBytes(Path.Combine(folder, $"{id}.wem"), Riff(Format(frames, 48000), Data()));
        string package = folder + ".pak";
        await OmegaStrikersPackage.CreateAsync(folder, Original, package, referenceHash, default);
        return package;
    }

    private Task<MusicReconciler> Open(params string[] paths) =>
        MusicReconciler.OpenAsync(Original, paths, referenceHash, default);

    [Fact]
    public async Task CombinedPakCanReplaceAnOldOutputButNeverAnInput()
    {
        string first = await MediaOnly("first", 58, 12000, true);
        string second = await MediaOnly("second", 58, 24000, false);
        using var session = await Open(first, second);
        var choices = new Dictionary<uint, string> { [58] = second };
        byte[] before = File.ReadAllBytes(first);
        await Assert.ThrowsAsync<IOException>(() => session.WriteAsync(first, choices, overwrite: new(first)));
        Assert.Equal(before, File.ReadAllBytes(first));
        File.WriteAllText(Output, "old");
        var files = await session.WriteAsync(Output, choices, overwrite: new(Output));
        Assert.Equal(session.Options.Single(o => o.Package == second).Sha256, Assert.Single(files).Sha256);
        Assert.Contains("Media/58.wem", OmegaStrikersPackage.ListFiles(Output));
    }

    [Fact]
    public async Task PreviewResolvesExactSessionCandidateAndNeverChangesTheChoice()
    {
        string first = await MediaOnly("first", 58, 12000, true);
        string second = await MediaOnly("second", 58, 24000, false);
        var inputs = new[] { first, second }.ToDictionary(p => p, File.ReadAllBytes);
        using var session = await Open(first, second);
        var a = session.Options.Single(o => o.Package == first);
        var b = session.Options.Single(o => o.Package == second);
        string copy = session.MediaPath(a);
        Assert.NotEqual(copy, session.MediaPath(b));
        Assert.Equal(a.Sha256, await ModProject.HashAsync(copy, default));
        Assert.Equal(b.Sha256, await ModProject.HashAsync(session.MediaPath(b), default));
        using var other = await Open(first, second);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.PreviewAsync(other.Options.First(), ""));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PreviewAsync(a, "", new(true)));
        var decoder = await Assert.ThrowsAsync<IOException>(() => session.PreviewAsync(b, ""));
        Assert.Contains("vgmstream-cli", decoder.Message);
        File.WriteAllBytes(copy, [0]);
        var changed = await Assert.ThrowsAsync<InvalidDataException>(() => session.PreviewAsync(a, ""));
        Assert.Contains("changed", changed.Message);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.WriteAsync(Output, new Dictionary<uint, string>()));
        var files = await session.WriteAsync(Output, new Dictionary<uint, string> { [58] = second });
        Assert.Equal(b.Sha256, Assert.Single(files).Sha256);
        foreach (var pair in inputs) Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
    }

    [Fact]
    public async Task ReconcileSelectsConflictingTrackAndPreservesUnrelatedMediaAndInputs()
    {
        string intro = await SingleMod(57, 12000);
        string theme = await SingleMod(58, 36000);
        string alternative = await SingleMod(58, 24000);
        var before = new[] { intro, theme, alternative, Original }.ToDictionary(p => p, File.ReadAllBytes);
        using var merge = await Open(intro, theme, alternative);
        Assert.Equal(3, merge.Options.Count());
        await Assert.ThrowsAsync<InvalidDataException>(() => merge.WriteAsync(Output, new Dictionary<uint, string>()));
        Assert.False(File.Exists(Output));
        var choices = new Dictionary<uint, string> { [58] = alternative };
        var files = await merge.WriteAsync(Output, choices);
        Assert.Equal(3, files.Length);
        Assert.Equal(merge.Options.Single(o => o.Package == alternative).Sha256, files[2].Sha256);
        using var reopened = await Open(Output, intro);
        Assert.Contains(reopened.Options, o => o.Id == 58 && o.DurationMs == 500);
        Assert.Contains(reopened.Options, o => o.Package == Output && o.Id == 57 && o.DurationMs == 250);
        await Assert.ThrowsAsync<IOException>(() => merge.WriteAsync(Output, choices));
        foreach (var pair in before) Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
    }

    [Fact]
    public async Task FullRepeatRequiresLinkedSelectionAndPreservesPlaylist()
    {
        await PrepareAsync(true, true);
        await Create();
        string other = await SingleMod(58, 24000);
        using var merge = await Open(Output, other);
        string result = Path.Combine(root.FullName, "result.pak");
        var choices = new Dictionary<uint, string> { [57] = Output, [58] = other };
        await Assert.ThrowsAsync<InvalidDataException>(() => merge.WriteAsync(result, choices));
        choices[58] = Output;
        await merge.WriteAsync(result, choices);
        Assert.Equal(File.ReadAllBytes(Output), File.ReadAllBytes(result));
    }

    [Fact]
    public async Task RejectsUntrustedArchiveAndIncompleteSelection()
    {
        await PrepareAsync();
        await Create();
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(Output, Output));
        string bad = Path.Combine(root.FullName, "bad.pak");
        byte[] bytes = File.ReadAllBytes(Output);
        foreach (int index in new[] { 0, 53, bytes.Length - 44, bytes.Length - 1 })
        {
            byte[] corrupt = (byte[])bytes.Clone();
            corrupt[index] ^= 1;
            File.WriteAllBytes(bad, corrupt);
            await Assert.ThrowsAsync<InvalidDataException>(() => Open(Output, bad));
        }
        File.WriteAllBytes(bad, bytes[..12]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(Output, bad));
    }

    [Fact]
    public async Task MusicReaderSupportsMoreThanTwoMediaAndRejectsUnexpectedEntries()
    {
        foreach (bool valid in new[] { true, false })
        {
            string path = Path.Combine(root.FullName, $"{valid}.pak");
            using var sample = new MemoryStream(new byte[64]);
            await using (var pak = File.Create(path))
                await PakV3.WriteAsync(pak, Mount, [new("Event/mus.bnk", sample),
                    new("Media/1.wem", sample), new("Media/2.wem", sample),
                    new(valid ? "Media/3.wem" : "Other/file.txt", sample)], default);
            var dir = root.CreateSubdirectory(valid.ToString());
            Task<uint[]> Load() => PakV3.ReadMusicAsync(path, dir.FullName, 64, default);
            if (valid) Assert.Equal(new uint[] { 1, 2, 3 }, (await Load()).Order());
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(Load);
                Assert.Empty(dir.GetFiles());
            }
        }
    }

    private async Task<string> MediaOnly(string name, uint id, int frames, bool direct)
    {
        string path = Path.Combine(root.FullName, name + ".pak");
        using var wem = new MemoryStream(Riff(Format(frames, 48000), Data()));
        await using var pak = File.Create(path);
        await PakV3.WriteAsync(pak, direct ? Mount + "Media/" : Mount,
            [new(direct ? $"{id}.wem" : $"Media/{id}.wem", wem)], default);
        return path;
    }

    [Fact]
    public async Task MediaOnlyConflictsAllowEitherVersionWithoutAddingABank()
    {
        string first = await MediaOnly("first", 58, 12000, true);
        string second = await MediaOnly("second", 58, 24000, false);
        string other = await MediaOnly("other", 57, 4800, true);
        using var merge = await Open(first, second, other);
        Assert.Equal([first, second, other], merge.PackagesWithoutBank);
        Assert.All(merge.Options, o => Assert.False(o.UsesBankEdits));
        await Assert.ThrowsAsync<InvalidDataException>(() => merge.WriteAsync(Output, new Dictionary<uint, string>()));
        foreach (string choice in new[] { first, second })
        {
            string output = choice + ".merged.pak";
            var files = await merge.WriteAsync(output, new Dictionary<uint, string> { [58] = choice });
            Assert.Equal(2, files.Length);
            Assert.All(files, f => Assert.EndsWith(".wem", f.Path));
            Assert.Equal(merge.Options.Single(o => o.Package == choice).Sha256, files[1].Sha256);
            using var check = await Open(output, other);
            Assert.Contains(output, check.PackagesWithoutBank);
        }
    }

    [Fact]
    public async Task IdenticalMediaWithDifferentTimingRequiresAChoiceAndMixedPakReopens()
    {
        // The original fixture is 500 ms. Use the same 750 ms WEM with and without retiming.
        string game = await MediaOnly("default", 58, 36000, true);
        string custom = await SingleMod(58, 36000);
        string intro = await MediaOnly("intro", 57, 12000, true);
        using var merge = await Open(game, custom, intro);
        Assert.Equal(2, merge.PackagesWithoutBank.Count);
        Assert.Single(merge.Options.Where(o => o.Id == 58).Select(o => o.Sha256).Distinct());
        await Assert.ThrowsAsync<InvalidDataException>(() => merge.WriteAsync(Output, new Dictionary<uint, string>()));
        var files = await merge.WriteAsync(Output, new Dictionary<uint, string> { [58] = custom });
        Assert.Equal(3, files.Length);
        using var reopened = await Open(Output, intro);
        Assert.True(reopened.Options.Single(o => o.Id == 58).UsesBankEdits);
        Assert.All(reopened.Options.Where(o => o.Id == 57), o => Assert.False(o.UsesBankEdits));
        var plain = await merge.WriteAsync(Path.Combine(root.FullName, "plain.pak"),
            new Dictionary<uint, string> { [58] = game });
        Assert.All(plain, f => Assert.EndsWith(".wem", f.Path));
    }

    [Fact]
    public async Task MediaMountRejectsNestedPathsAndUnknownMedia()
    {
        string good = await MediaOnly("good", 58, 12000, true);
        string bad = await MediaOnly("unknown", 8888, 12000, true);
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(good, bad));
        string nested = Path.Combine(root.FullName, "nested.pak");
        using var wem = new MemoryStream(Riff(Format(24000, 48000), Data()));
        await using (var pak = File.Create(nested))
            await PakV3.WriteAsync(pak, Mount + "Media/", [new("Media/58.wem", wem)], default);
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(good, nested));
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

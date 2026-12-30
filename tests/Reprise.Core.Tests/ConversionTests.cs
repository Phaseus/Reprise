using System.Security.Cryptography;
using static Reprise.Core.Tests.MusicFixture;
using static Reprise.Core.Tests.WemFixture;

namespace Reprise.Core.Tests;

public sealed class ConversionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Conversion-");
    private readonly ConversionRequest request;
    private readonly SyntheticTools tools = new();

    public ConversionTests()
    {
        request = new(Path.Combine(root.FullName, "mus.bnk"), 58, Path.Combine(root.FullName, "song.wav"),
            Path.Combine(root.FullName, "set"), "unused", "unused", IntroId: 57);
        File.WriteAllBytes(request.BankPath, Pair(streamType: 0, memorySize: 123456));
        File.WriteAllBytes(request.ReplacementPath, Pcm(length: 48000 * 4));
    }

    public void Dispose() => root.Delete(recursive: true);

    private Task<ConversionReport> ConvertSet(ConversionRequest? settings = null, CancellationToken token = default) =>
        ReplacementConverter.ConvertAsync(settings ?? request, tools, token);

    private ModSettings Settings => new(request.BankPath, root.FullName, "", "", "");
    private string Package => Path.Combine(root.FullName, "mix.pak");
    private string Project => Path.Combine(root.FullName, "Projects", "mix.reprise");
    private string Legacy => Path.ChangeExtension(Package, ".reprise");
    private string BankHash => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(request.BankPath)));
    private SongEdit Single(uint id) => new(id, null, request.ReplacementPath, 0, [], false, default);

    [Fact]
    public void AutoSelectionRejectsLooseAndInvalidAuthoringFiles()
    {
        string console = Path.Combine(root.FullName, "WwiseConsole.exe");
        string encoder = Path.Combine(root.FullName, "wav2wem.exe");
        Assert.Equal(WemEncoder.Wav2Wem, SetupDiscovery.DefaultEncoder(null));
        File.WriteAllText(console, "not an executable");
        Assert.False(SetupDiscovery.IsAuthoringInstall(console));
        File.WriteAllText(Path.Combine(root.FullName, "Wwise.exe"), "");
        File.WriteAllText(Path.Combine(root.FullName, "AKBase.dll"), "");
        Assert.Equal(WemEncoder.Wav2Wem, SetupDiscovery.DefaultEncoder(console));
        File.WriteAllText(encoder, "never execute");
        var found = SetupDiscovery.FindTools([root.FullName], []);
        Assert.Equal(encoder, found.Wav2Wem);
        Assert.Equal(WemEncoder.Wav2Wem, SetupDiscovery.DefaultEncoder(found.Console));
    }

    [Fact]
    public async Task IndependentEncoderPreservesExistingOutputAndDoesNotStartAuthoring()
    {
        var encoder = new AudioConversionTools("", "missing.exe", WemEncoder.Wav2Wem);
        string work = Directory.CreateDirectory(Path.Combine(root.FullName, "work space")).FullName;
        string output = Path.Combine(work, "encoded");
        string target = Path.Combine(Directory.CreateDirectory(Path.Combine(output, "Windows")).FullName, "57.wem");
        string input = Path.Combine(work, "57.wav");
        Assert.Equal([input, "-o", target], AudioConversionTools.Wav2WemArguments(input, target));
        File.WriteAllText(target, "existing");
        await Assert.ThrowsAsync<IOException>(() => encoder.EncodeAsync(work, [input], output, default));
        Assert.Equal("existing", File.ReadAllText(target));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            encoder.EncodeAsync(work, [Path.Combine(work, "58.wav")], output, default));
        Assert.False(File.Exists(Path.Combine(work, "audio.wsources")));
    }

    [Fact]
    public async Task ModDetailsKeepGameEntriesByteIdenticalAndProjectIndependentOfPakOptOut()
    {
        var details = new ModMetadata("音楽", "Author", "https://example.org/mod",
            System.Buffers.Text.Base64Url.EncodeToString(new byte[256 * 256 * 4]), ModVersion: "v2.10.0-beta.3");
        foreach (bool multi in new[] { false, true })
        {
            SongEdit[] songs = multi ? [Single(57), Single(58)] : [Single(58)];
            byte[]? baseline = null;
            foreach (bool share in new[] { false, true })
            {
                var settings = Settings with { Metadata = details, IncludePakMetadata = share };
                string pak = Path.Combine(root.FullName, $"mix-{multi}-{share}.pak");
                var project = await ModBatch.ExportAsync(settings, songs, pak, null, default, BankHash, tools);
                LibraryTrack[] library = songs.Select(s => new LibraryTrack(s.Id, "Song", null, request.BankPath,
                    null, null, null, true, null)).ToArray();
                using var saved = await OpenedMod.OpenAsync(Settings, project, library, default, BankHash);
                Assert.Equal(details, saved.Metadata);
                Assert.Equal(details, await ModProject.ReadMetadataAsync(project));
                Assert.Equal(share ? details : null, OmegaStrikersPackage.ReadMetadata(pak));
                using var session = await MusicReconciler.OpenAsync(request.BankPath, [pak], BankHash, default, importing: true);
                Assert.Equal(share ? details : null, session.ImportedDetails);
                Assert.Equal(songs.Select(s => s.Id), session.Options.Select(o => o.Id));
                var bytes = File.ReadAllBytes(pak);
                if (!share)
                {
                    // The v3 footer begins 44 bytes from EOF. Its index offset ends the game data.
                    int end = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(bytes.Length - 36)));
                    baseline = bytes[..end];
                }
                else
                {
                    Assert.True(bytes.AsSpan(0, baseline!.Length).SequenceEqual(baseline));
                    Assert.StartsWith("Reprise/", OmegaStrikersPackage.ListFiles(pak)[^1]);
                    bytes[baseline.Length + 53] ^= 1;
                    File.WriteAllBytes(pak, bytes);
                    Assert.Throws<InvalidDataException>(() => OmegaStrikersPackage.ReadMetadata(pak));
                    await Assert.ThrowsAsync<InvalidDataException>(() =>
                        MusicReconciler.OpenAsync(request.BankPath, [pak], BankHash, default, importing: true));
                }
            }
        }
    }

    [Fact]
    public async Task BatchCombinesTwoTracksWithoutLeavingConversionFolders()
    {
        var hash = BankHash;
        await ModBatch.ExportAsync(Settings, [Single(57), Single(58)], Package, null, default, hash, tools);
        using var session = await MusicReconciler.OpenAsync(request.BankPath, [Package], hash, default, importing: true);
        Assert.Equal([57u, 58u], session.Options.Select(o => o.Id));
        Assert.Equal("Projects", Assert.Single(root.GetDirectories()).Name);
        Assert.False(File.Exists(Legacy));
        Assert.Equal(hash, BankHash);
        Assert.True(File.Exists(Project));
        await Assert.ThrowsAsync<IOException>(() =>
            ModBatch.ExportAsync(Settings, [Single(57)], Package, null, default, hash, tools));
    }

    [Fact]
    public async Task ConfirmedReexportReplacesOnlyTheNamedPakAndKeepsPriorProjects()
    {
        string pak = OmegaStrikersPackage.ModPaths(root.FullName, "S4League").Package;
        Assert.Equal("OmegaStrikers-Windows_S4League_P.pak", Path.GetFileName(pak));
        Task<string> Export(uint id, PakOverwrite? overwrite = null) =>
            ModBatch.ExportAsync(Settings, [Single(id)], pak, null, default, BankHash, tools, overwrite);
        string first = await Export(57);
        byte[] previous = File.ReadAllBytes(first);
        // A legacy conversion folder with the same name must remain untouched.
        string folder = root.CreateSubdirectory("S4League").FullName;
        Assert.Throws<IOException>(() => OmegaStrikersPackage.ModPaths(root.FullName, "S4League"));
        Assert.Equal(pak, OmegaStrikersPackage.ModPaths(root.FullName, "S4League", allowExistingPackage: true).Package);
        await Assert.ThrowsAsync<IOException>(() => Export(58));
        string second = await Export(58, new(pak));
        Assert.EndsWith(" (2).reprise", second);
        Assert.Equal(previous, File.ReadAllBytes(first));
        Assert.Equal(58u, Assert.Single(await ModProject.ListMediaAsync(second, default)));
        Assert.Contains("Media/58.wem", OmegaStrikersPackage.ListFiles(pak));
        Assert.DoesNotContain("Media/57.wem", OmegaStrikersPackage.ListFiles(pak));
        Assert.EndsWith(" (3).reprise", await Export(57, new(pak)));
        Assert.True(Directory.Exists(folder));
        Assert.Equal(58u, Assert.Single(await ModProject.ListMediaAsync(second, default)));
    }

    [Fact]
    public async Task FailedOrCancelledOverwriteLeavesTheOriginalPakIntact()
    {
        File.WriteAllText(Package, "original");
        var approved = new PakOverwrite(Package);
        tools.Fault = "failed";
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModBatch.ExportAsync(Settings, [Single(58)], Package, null, default, BankHash, tools, approved));
        Assert.Equal("original", File.ReadAllText(Package));
        tools.Fault = null;
        using var cancel = new CancellationTokenSource();
        tools.Cancel = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ModBatch.ExportAsync(Settings, [Single(58)], Package, null, cancel.Token, BankHash, tools, approved));
        Assert.Equal("original", File.ReadAllText(Package));
        Assert.False(File.Exists(Project));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task OverwriteDoesNotFollowAChangedOrRedirectedDestination()
    {
        File.WriteAllText(Package, "before");
        var approved = new PakOverwrite(Package);
        File.AppendAllText(Package, " changed");
        await Assert.ThrowsAsync<IOException>(() =>
            ModBatch.ExportAsync(Settings, [Single(58)], Package, null, default, BankHash, tools, approved));
        string other = Path.Combine(root.FullName, "other.pak");
        File.Copy(Package, other);
        Assert.Throws<IOException>(() => OmegaStrikersPackage.CheckDestination(other, "", new(Package)));
        Assert.Equal("before changed", File.ReadAllText(Package));
        Assert.Null(tools.Decoded);
        foreach (string folder in new[] { "Paks", "Original", "ReplacementAudio", "Extracted" })
        {
            string protectedPath = Path.Combine(root.CreateSubdirectory(folder).FullName, "mod.pak");
            File.Copy(Package, protectedPath);
            Assert.Throws<IOException>(() => new PakOverwrite(protectedPath));
        }
    }

    [Fact]
    public async Task ProjectRestoresFullSourcesButSameNamedPakAlwaysRequiresItsOwnDecoder()
    {
        var edit = Single(58) with
        {
            IntroId = 57, Selection = 2, Fades = new(120, 50), VolumeMatch = new(-20, -15, -2), TrackTitle = "Artist — Song",
            Loops = [new("Alternate", 100, 48000, RepeatMode.RepeatOnce),
                new("Active", 14000, 42000, RepeatMode.Continuous) { RepeatFromStart = true, CrossfadeMs = 35 }]
        };
        await ModBatch.ExportAsync(Settings, [edit], Package, null, default, BankHash, tools);
        LibraryTrack[] library = [new(58, "Theme", null, request.BankPath, null, 57, 100, true, null)];
        string source;
        using (var mod = await OpenedMod.OpenAsync(Settings, Project, library, default, BankHash))
        {
            Assert.False(mod.Recovered);
            var restored = Assert.Single(mod.Songs);
            source = restored.AudioPath;
            Assert.Equal(edit.Selected, restored.Selected);
            Assert.Equal(edit.Loops, restored.Loops);
            Assert.Equal(edit.Fades, restored.Fades);
            Assert.Equal(edit.VolumeMatch, restored.VolumeMatch);
            Assert.Equal(edit.TrackTitle, restored.TrackTitle);
            Assert.Equal(File.ReadAllBytes(request.ReplacementPath), File.ReadAllBytes(source));
        }
        Assert.False(File.Exists(source));
        async Task CheckArchiveAsync()
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                OpenedMod.OpenAsync(Settings, Package, library, default, BankHash));
            Assert.Contains("vgmstream-cli", error.Message);
        }
        await CheckArchiveAsync();
        File.Move(Project, Legacy);
        await CheckArchiveAsync();
        using (var old = await OpenedMod.OpenAsync(Settings, Legacy, library, default, BankHash))
        {
            Assert.False(old.Recovered);
            Assert.Equal(edit.Loops, Assert.Single(old.Songs).Loops);
        }
        File.Move(Legacy, Project);
        File.AppendAllText(Package, "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => OpenedMod.OpenAsync(Settings, Package, library, default, BankHash));
        using var standalone = await OpenedMod.OpenAsync(Settings, Project, library, default, BankHash);
        Assert.Single(standalone.Songs);
    }

    [Fact]
    public async Task ThemeOnlyProjectKeepsProfileIntroUntouched()
    {
        await ModProject.WriteAsync(Legacy, BankHash, BankHash, [Single(58)], default);
        LibraryTrack[] library = [new(58, "Theme", null, request.BankPath, null, 57, 100, true, null)];
        using var mod = await OpenedMod.OpenAsync(Settings, Legacy, library, default, BankHash);
        Assert.Null(Assert.Single(mod.Songs).IntroId);
    }

    [Fact]
    public async Task SaveDraftRoundTripsWithoutEncoderOrPakAndNeverOverwrites()
    {
        var original = File.ReadAllBytes(request.ReplacementPath);
        var edit = Single(58) with
        {
            Selection = 1, Loops = [new("Try this", 4000, 48000, RepeatMode.RepeatOnce)], Fades = new(125, 35)
        };
        string saved = await ModProject.SaveAsync(Settings, [edit], root.FullName, "mix", default, BankHash);
        Assert.Equal(Project, saved);
        Assert.False(File.Exists(Package));
        Assert.Equal(original, File.ReadAllBytes(request.ReplacementPath));
        var bytes = File.ReadAllBytes(saved);
        await Assert.ThrowsAsync<IOException>(() => ModProject.SaveAsync(Settings, [Single(57)], root.FullName, "mix", default, BankHash));
        await Assert.ThrowsAsync<IOException>(() => ModBatch.ExportAsync(Settings, [Single(57)], Package, null, default, BankHash, tools));
        Assert.Equal(bytes, File.ReadAllBytes(saved));
        File.Delete(request.ReplacementPath);
        LibraryTrack[] library = [new(58, "Theme", null, request.BankPath, null, null, null, true, null)];
        using var mod = await OpenedMod.OpenAsync(Settings, saved, library, default, BankHash);
        var restored = Assert.Single(mod.Songs);
        Assert.Equal(original, File.ReadAllBytes(restored.AudioPath));
        Assert.Equal(edit.Selected, restored.Selected);
        Assert.Equal(edit.Fades, restored.Fades);
        Assert.False(File.Exists(Package));
    }

    [Fact]
    public async Task ExplicitOverwriteVerifiesProjectAndPreservesPakAndSources()
    {
        var source = File.ReadAllBytes(request.ReplacementPath);
        File.WriteAllText(Package, "existing Pak");
        string path = await ModProject.SaveAsync(Settings, [Single(58)], root.FullName, "mix", default, BankHash);
        Assert.Equal(path, ModProject.ExistingProject(root.FullName, "mix"));
        Task<string> Replace(string target, CancellationToken token = default) =>
            ModProject.SaveToAsync(Settings, [Single(57)], target, true, token, BankHash);
        Assert.Equal(path, await Replace(path));
        Assert.Equal(57u, Assert.Single(await ModProject.ReadAsync(path, BankHash, null, null, default)).Id);
        Assert.Equal(source, File.ReadAllBytes(request.ReplacementPath));
        var saved = File.ReadAllBytes(path);
        await Assert.ThrowsAsync<IOException>(() => Replace(Package));
        Assert.Equal("existing Pak", File.ReadAllText(Package));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Replace(path, new(true)));
        File.WriteAllText(request.ReplacementPath, "broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => Replace(path));
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(path)!));
        File.Move(path, Legacy);
        Assert.Equal(Legacy, ModProject.ExistingProject(root.FullName, "mix"));
    }

    [Fact]
    public async Task InvalidOrCancelledDraftPublishesNothing()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Task<string> Save(string name, CancellationToken token = default) =>
            ModProject.SaveAsync(Settings, [Single(58)], root.FullName, name, token, BankHash);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save("mix", cancel.Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Save("../mix"));
        File.WriteAllText(request.ReplacementPath, "broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => Save("mix"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(GameFolders.Projects(root.FullName)));
        Assert.False(File.Exists(Package));
    }

    [Fact]
    public async Task ExportAndSaveLeaveLegacyProjectAlone()
    {
        File.WriteAllText(Legacy, "previous project");
        await Assert.ThrowsAsync<IOException>(() => ModBatch.ExportAsync(Settings, [Single(58)], Package, null, default, BankHash, tools));
        await Assert.ThrowsAsync<IOException>(() => ModProject.SaveAsync(Settings, [Single(58)], root.FullName, "mix", default, BankHash));
        Assert.Equal("previous project", File.ReadAllText(Legacy));
        Assert.False(File.Exists(Project));
        Assert.False(File.Exists(Package));
    }

    [Theory]
    [InlineData("Paks")]
    [InlineData("Original")]
    [InlineData("Extracted")]
    [InlineData("ReplacementAudio")]
    public async Task DraftRejectsProtectedLocationsBeforeCreatingFolders(string folder)
    {
        string output = Path.Combine(root.FullName, folder, "Game");
        await Assert.ThrowsAsync<IOException>(() =>
            ModProject.SaveAsync(Settings, [Single(58)], output, "mix", default, BankHash));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task CancelledBatchLeavesNoOutput()
    {
        using var cancel = new CancellationTokenSource();
        tools.Cancel = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ModBatch.ExportAsync(Settings, [Single(57), Single(58)], Package, null, cancel.Token, BankHash, tools));
        Assert.False(File.Exists(Package));
        Assert.False(File.Exists(Project));
        Assert.Empty(root.GetDirectories());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(44)]
    [InlineData(-1)]
    [InlineData(-2)]
    public async Task DamagedProjectIsRejected(int offset)
    {
        await ModProject.WriteAsync(Legacy, BankHash, BankHash, [Single(57)], default);
        byte[] bytes = File.ReadAllBytes(Legacy);
        if (offset == -2) bytes = bytes[..^1];
        else bytes[offset < 0 ? bytes.Length - 1 : offset] ^= 1;
        File.WriteAllBytes(Legacy, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => ModProject.ReadAsync(Legacy, BankHash, null, null, default));
    }

    [Fact]
    public async Task OverlapAndFailedSecondConversionDoNotPublishPartialBatch()
    {
        Assert.Throws<InvalidDataException>(() => ModProject.ValidateSet([Single(57), Single(58) with { IntroId = 57 }]));
        tools.Fault = "failed";
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModBatch.ExportAsync(Settings, [Single(57), Single(58)], Package, null, default, BankHash, tools));
        Assert.Contains("WEM 58", error.Message);
        Assert.False(File.Exists(Package));
        Assert.False(File.Exists(Project));
        Assert.Empty(root.GetDirectories());
    }

    // Synthetic WEMs test metadata and inventory. A separate integration check exercises real codecs.
    private sealed class SyntheticTools : IAudioConversionTools
    {
        internal int FrameDelta;
        internal bool Partial;
        internal string? Fault;
        internal CancellationTokenSource? Cancel;
        internal byte[]? Decoded;
        internal readonly List<byte> Combined = [];

        public Task DecodeAsync(string input, string pcm, int rate, int channels, long byteLimit, CancellationToken token)
        {
            Decoded = new byte[(rate + FrameDelta) * channels * 2 + (Partial ? 1 : 0)];
            new Random(62).NextBytes(Decoded);
            return File.WriteAllBytesAsync(pcm, Decoded, token);
        }

        public Task EncodeAsync(string work, string[] waves, string output, CancellationToken token)
        {
            var directory = Directory.CreateDirectory(Path.Combine(output, "Windows"));
            foreach (string wave in waves)
            {
                var info = ReplacementAudioInspector.InspectFile(wave).Metadata!;
                Combined.AddRange(File.ReadAllBytes(wave)[44..]);
                bool main = Path.GetFileName(wave) == "58.wav";
                var fault = main ? Fault : null;
                int frames = (int)info.SampleCount;
                byte[] fmt = Format(frames + (fault == "duration" ? 1 : 0),
                    (uint)info.SampleRateHz + (fault == "rate" ? 1u : 0u),
                    fault == "channels" ? (ushort)1 : (ushort)info.Channels);
                byte[] encoded = fault switch
                {
                    "codec" => Pcm(length: frames * 4),
                    "loop" => Riff(fmt, Sampler(0, 1), Data()),
                    "truncated" => Riff(fmt, Data())[..^1],
                    "failed" => throw new IOException("Conversion failed"),
                    _ => Riff(fmt, Data())
                };
                if (fault != "missing")
                    File.WriteAllBytes(Path.Combine(directory.FullName, Path.GetFileNameWithoutExtension(wave) + ".wem"), encoded);
                Cancel?.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportReassemblesPcmAndMatchesBankWithoutChangingInputs(bool repeat)
    {
        byte[] bank = File.ReadAllBytes(request.BankPath);
        byte[] song = File.ReadAllBytes(request.ReplacementPath);
        var result = await ConvertSet(request with { RepeatFullSong = repeat });
        Assert.Equal(bank, File.ReadAllBytes(request.BankPath));
        Assert.Equal(song, File.ReadAllBytes(request.ReplacementPath));
        Assert.Equal(tools.Decoded!, tools.Combined.ToArray());
        Assert.Equal(4806, result.Bank.SplitSample);
        Assert.Equal(new long[] { 0, 4806 }, result.Parts.Select(p => p.StartFrame));
        Assert.Equal(new long[] { 4806, 48000 }, result.Parts.Select(p => p.EndFrameExclusive));
        Assert.Equal(3, Directory.GetFiles(request.OutputDirectory).Length);
        Assert.Empty(Directory.GetDirectories(request.OutputDirectory));
        Assert.Single(root.GetDirectories());
        var copy = File.ReadAllBytes(result.Bank.OutputPath!);
        Assert.Equal(bank.Length, copy.Length);
        Assert.Equal(result.Bank.ExpectedSha256, Convert.ToHexString(SHA256.HashData(copy)));
        Assert.Equal(repeat ? 2 : 0, result.Bank.Edits.Count(e => e.Field == BankField.PlaylistLoop));
        Assert.Equal(2, result.Bank.Edits.Count(e => e.Field == BankField.InMemoryMediaSize));
        var parsed = await MediaInspector.InspectAsync(result.Bank.OutputPath!).SingleAsync();
        Assert.Equal(2, parsed.MediaAnalysis!.MatchedRoutes);
        foreach (var part in result.Parts)
        {
            byte[] file = File.ReadAllBytes(part.Path);
            Assert.Equal(file.Length, (long)part.Size);
            Assert.Equal(part.Sha256, Convert.ToHexString(SHA256.HashData(file)));
            var source = parsed.Sources.Single(s => s.SourceId == part.SourceId);
            Assert.Equal(part.Size, source.InMemorySize);
            Assert.Equal(part.Size, BitConverter.ToUInt32(copy, checked((int)source.Offset + 9)));
        }
        for (int i = 0; i < bank.Length; i++)
            if (bank[i] != copy[i])
                Assert.Contains(result.Bank.Edits, e => i >= e.Offset && i < e.Offset + e.Width);
        await Assert.ThrowsAsync<IOException>(() => ConvertSet());
        Assert.Equal(copy, File.ReadAllBytes(result.Bank.OutputPath!));
    }

    [Theory]
    [InlineData(12000, 36000, 12000)]
    [InlineData(0, 36000, 18000)]
    [InlineData(1200, 3600, 1200)]
    public async Task CustomLoopExportsOnlyThroughBAndVerifiesPackage(int a, int b, int split)
    {
        byte[] original = File.ReadAllBytes(request.ReplacementPath);
        var result = await ConvertSet(request with
        {
            CustomLoop = new("Custom", a, b, RepeatMode.Continuous), RepeatFullSong = a == 0
        });
        Assert.Equal(original, File.ReadAllBytes(request.ReplacementPath));
        Assert.Equal(tools.Decoded![..(b * 4)], tools.Combined.ToArray());
        Assert.Equal(split, result.Bank.SplitSample);
        Assert.Equal(b - split, result.Parts[1].Metadata.SampleCount);
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(request.BankPath)));
        string output = Path.Combine(root.FullName, "override.pak");
        Task<PackageReport> Package(ConversionReport report) => OmegaStrikersPackage.CreateAsync(
            request.OutputDirectory, request.BankPath, output, hash, default, report);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Package(result with { Bank = result.Bank with { SplitSample = split + 1 } }));
        Assert.False(File.Exists(output));
        var package = await Package(result);
        Assert.Equal(a == 0, package.RepeatFullSong);
        Assert.Equal(split / 48d, package.IntroMs);
        Assert.Equal((b - split) / 48d, package.MainMs);
    }

    private static byte[] AutomatedPair(bool padded, uint shape = 7) =>
        Pair(streamType: 0, memorySize: 123456, themeExit: padded ? 498 : 500,
            padded: padded, introTrim: padded ? -0.01 : -11, envelopes: (w, id) =>
            {
                if (id == 57)
                {
                    w.Write(padded ? 1u : 0u);
                    if (padded) Curve(w, 4, (0, 1, 9), (.099f, 1, shape), (.100125f, 0, 9));
                    return;
                }
                w.Write(padded ? 2u : 1u);
                if (padded) Curve(w, 3, (0, 0, 1), (.015f, 1, 9));
                Curve(w, 4, (0, 1, 9), (.495f, 1, padded ? 0u : shape), (.5f, 0, 9));
            });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task NormalizesPairedClipWindowsAndReopensPackage(bool padded, bool full)
    {
        var original = AutomatedPair(padded);
        File.WriteAllBytes(request.BankPath, original);
        var edit = Single(58) with
        {
            IntroId = 57, Selection = 1,
            Loops = [new("Custom", 12000, 36000, RepeatMode.Continuous) { RepeatFromStart = full }]
        };
        await ModBatch.ExportAsync(Settings, [edit], Package, null, default, BankHash, tools);
        using var session = await MusicReconciler.OpenAsync(request.BankPath, [Package], BankHash, default, importing: true);
        Assert.Equal(2, session.Options.Count());
        Assert.All(session.Options, o => Assert.Equal(full, o.RepeatFullSong));
        var conversion = await ConvertSet(request with { CustomLoop = edit.Selected, RepeatFullSong = full });
        var copy = SoundBankInspector.InspectFile(conversion.Bank.OutputPath!, default, true);
        Assert.False(copy.HasErrors);
        foreach (var clip in copy.Clips)
        {
            Assert.Equal(0, clip.PlayAtMs);
            Assert.Equal(0, clip.BeginTrimMs);
            Assert.Equal(0, clip.EndTrimMs);
            var track = copy.Music!.Tracks.Single(t => t.Id == clip.TrackId);
            var timing = copy.Music.Nodes.Single(n => n.Id == track.ParentId).Timing!;
            Assert.Equal(0, timing.EntryCandidateMs);
            Assert.Equal(clip.SourceDurationMs, timing.ExitCandidateMs);
            Assert.Equal(clip.SourceDurationMs, timing.DurationMs);
            Assert.All(track.Automations.SelectMany(c => c.Points), point => Assert.Equal(1, point.Value));
        }
        Assert.Equal(original, File.ReadAllBytes(request.BankPath));
    }

    [Fact]
    public async Task UnknownPairedFadeRefusesBeforeDecode()
    {
        File.WriteAllBytes(request.BankPath, AutomatedPair(true, 6));
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Null(tools.Decoded);
    }

    [Theory]
    [InlineData(0.008012821, false)]
    [InlineData(0.013338669, true)]
    public async Task PairedExportPreservesSubFrameExitMargin(double margin, bool full)
    {
        File.WriteAllBytes(request.BankPath, Pair(streamType: 0, memorySize: 123456, themeExit: 500 - margin));
        var edit = Single(58) with
        {
            IntroId = 57, Selection = 1,
            Loops = [new("Custom", 12000, 36000, RepeatMode.Continuous) { RepeatFromStart = full }]
        };
        await ModBatch.ExportAsync(Settings, [edit], Package, null, default, BankHash, tools);
        using var session = await MusicReconciler.OpenAsync(request.BankPath, [Package], BankHash, default, importing: true);
        Assert.Equal(2, session.Options.Count());
        var conversion = await ConvertSet(request with { CustomLoop = edit.Selected, RepeatFullSong = full });
        var parsed = SoundBankInspector.InspectFile(conversion.Bank.OutputPath!, default, true);
        var timing = parsed.Music!.Nodes.Single(n => n.Id == 51).Timing!;
        Assert.Equal(margin, timing.DurationMs - timing.ExitCandidateMs!.Value, 8);
    }

    [Theory]
    [InlineData(499.975)]
    [InlineData(500.001)]
    public async Task PairedExportRejectsLargerOrNegativeExitMargins(double exit)
    {
        File.WriteAllBytes(request.BankPath, Pair(themeExit: exit));
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Null(tools.Decoded);
    }

    [Fact]
    public async Task CustomLoopScalesSourcePositionsToEncodedRate()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4005, 40000, 1), Data()));
        var result = await ConvertSet(request with { CustomLoop = new("Custom", 12001, 24001, RepeatMode.Continuous) });
        Assert.Equal(10001, result.Bank.SplitSample);
        Assert.Equal(20001, result.Pcm.SampleCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneFileIntroPreservesStructureAndVerifiesSchedule(bool repeatIntro)
    {
        byte[] original = SinglePlaylist();
        File.WriteAllBytes(request.BankPath, original);
        var result = await ConvertSet(request with
        {
            IntroId = null,
            CustomLoop = new("Custom", 12000, 36000, RepeatMode.Continuous) { RepeatFromStart = repeatIntro }
        });
        Assert.Equal(original, File.ReadAllBytes(request.BankPath));
        Assert.Equal(36000, Assert.Single(result.Parts).Metadata.SampleCount);
        Assert.Equal(tools.Decoded![..(36000 * 4)], tools.Combined.ToArray());
        Assert.Equal(repeatIntro ? 0 : 12000, result.Bank.SingleFileReturnFrame);
        var copy = await SoundBankInspector.InspectAsync(result.Bank.OutputPath!, default, true).SingleAsync();
        Assert.Equal(original.Length, copy.FileSize);
        Assert.Single(copy.Music!.Routes);
        var timing = copy.Music.Nodes.Single(n => n.Id == 50).Timing!;
        Assert.Equal(repeatIntro ? 0 : 250, timing.EntryCandidateMs);
        Assert.Equal(750, timing.ExitCandidateMs);
        Assert.Equal(750, timing.DurationMs);
        Assert.Equal(0, Assert.Single(copy.Clips).BeginTrimMs);
        Assert.Equal(repeatIntro, copy.Music.Nodes.Single(n => n.Id == 40).Rules.Single().PlayPreEntry);
        string hash = Convert.ToHexString(SHA256.HashData(original));
        string output = Path.Combine(root.FullName, "single.pak");
        var package = await OmegaStrikersPackage.CreateAsync(request.OutputDirectory, request.BankPath,
            output, hash, default, result);
        Assert.Equal(2, package.Files.Count);
        string other = Path.Combine(root.FullName, "other.pak");
        File.Copy(output, other);
        using var merge = await MusicReconciler.OpenAsync(request.BankPath, [output, other], hash, default);
        Assert.All(merge.Options, o => Assert.Equal(result.Bank.SingleFileReturnFrame, o.ReturnFrame));
        string merged = Path.Combine(root.FullName, "merged.pak");
        await merge.WriteAsync(merged, new Dictionary<uint, string>());
        Assert.Equal(File.ReadAllBytes(output), File.ReadAllBytes(merged));
    }

    private static void Curve(BinaryWriter writer, uint type, params (float Seconds, float Value, uint Shape)[] points)
    {
        writer.Write(0u);
        writer.Write(type);
        writer.Write((uint)points.Length);
        foreach (var point in points)
        {
            writer.Write(point.Seconds);
            writer.Write(point.Value);
            writer.Write(point.Shape);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task AutomatedLoopFlattensOnlySupportedEnvelopes(int kind)
    {
        var input = SinglePlaylist(automation: w =>
        {
            w.Write(kind == 4 ? 2u : 1u);
            if (kind == 0)
                Curve(w, 0, (-0.000004f, 0, 9), (.1f, 0, 4), (.2f, -.3f, 4), (1, -.3f, 4));
            else
                Curve(w, 3, (0, 0, 1), (.01f, 1, 9));
            if (kind == 4) Curve(w, 4, (0, 1, 9), (.9f, 1, 7), (1, 0, 9));
        });
        File.WriteAllBytes(request.BankPath, input);
        var result = await ConvertSet(request with { IntroId = null,
            CustomLoop = new("Loop", 12000, 36000, RepeatMode.Continuous), Fades = new(100, 150) });
        Assert.Equal(input, File.ReadAllBytes(request.BankPath));
        var copy = await SoundBankInspector.InspectAsync(result.Bank.OutputPath!, default, true).SingleAsync();
        Assert.Equal(input.Length, copy.FileSize);
        var curves = Assert.Single(copy.Music!.Tracks).Automations;
        Assert.Equal(kind == 4 ? 2 : 1, curves.Count);
        foreach (var curve in curves)
        {
            Assert.Equal(0f, curve.Points[0].Seconds);
            Assert.Equal(.75f, curve.Points[^1].Seconds);
            Assert.All(curve.Points, p => Assert.Equal(curve.Type == 0 ? 0f : 1f, p.Value));
        }
        Assert.Contains(result.Bank.Edits, e => e.Field == BankField.AutomationValue && e.Width == 4);
        var hash = Convert.ToHexString(SHA256.HashData(input));
        await OmegaStrikersPackage.CreateAsync(request.OutputDirectory, request.BankPath,
            Path.Combine(root.FullName, "auto.pak"), hash, default, result);
    }

    [Theory]
    [InlineData(1, .1f, 1)]
    [InlineData(3, 0f, 1)]
    [InlineData(3, .1f, 12)]
    public async Task UnknownOrUnorderedAutomationCannotExport(uint type, float time, uint shape)
    {
        File.WriteAllBytes(request.BankPath, SinglePlaylist(automation: w =>
        {
            w.Write(1u);
            Curve(w, type, (0, 0, shape), (time, 1, 9));
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(request with { IntroId = null,
            CustomLoop = new("Loop", 12000, 36000, RepeatMode.Continuous) }));
        Assert.Null(tools.Decoded);
        Assert.False(Directory.Exists(request.OutputDirectory));
    }

    [Theory]
    [InlineData(48010, false)]
    [InlineData(48011, true)]
    public async Task OnlyCompleteReplacementCanRepairAnIsolatedSizeMismatch(int samples, bool wrongDuration)
    {
        File.WriteAllBytes(request.BankPath, SinglePlaylist(memorySize: 123456));
        // 48,010 frames at 40 kHz match the fixture's 1200.25 ms exactly.
        File.WriteAllBytes(Path.Combine(root.FullName, "58.wem"), Riff(Format(samples, 40000), Data()));
        var plain = request with { IntroId = null };
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet(plain));
        var custom = plain with { CustomLoop = new("Loop", 12000, 36000, RepeatMode.Continuous) };
        if (wrongDuration)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet(custom));
            Assert.Null(tools.Decoded);
            return;
        }
        var result = await ConvertSet(custom);
        Assert.Contains(result.Bank.Warnings, w => w.Contains("byte count differs"));
        Assert.Equal(result.Parts[0].Size, result.Bank.Edits.Single(e => e.Field == BankField.InMemoryMediaSize).After);
    }

    [Fact]
    public async Task NonfiniteAutomationRejectedByParser()
    {
        File.WriteAllBytes(request.BankPath, SinglePlaylist(automation: w =>
        {
            w.Write(1u);
            Curve(w, 3, (0, float.NaN, 1), (.2f, 1, 9));
        }));
        var report = await SoundBankInspector.InspectAsync(request.BankPath, default, true).SingleAsync();
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Error && d.Chunk == "HIRC");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewAndSplitExportApplyTheSameFadesAndGainThroughB(bool matchVolume)
    {
        var fades = new AudioFades(400, 200);
        VolumeMatch? match = matchVolume ? new(-22, -16, -1) : null;
        var loop = new LoopRegion("Loop", 12000, 36000, RepeatMode.Continuous);
        await ConvertSet(request with { CustomLoop = loop, Fades = fades, VolumeMatch = match });
        byte[] source = tools.Decoded!;
        var cursor = new PreviewCursor(new(source, 48000, 2, [], null));
        cursor.SetRegion(loop);
        cursor.SetFades(fades);
        cursor.SetVolumeMatch(match);
        byte[] preview = new byte[loop.End * 4];
        Assert.Equal(preview.Length, cursor.Read(preview));
        Assert.Equal(preview, tools.Combined.ToArray());
        Assert.Equal(0, BitConverter.ToInt32(preview, 0));
        Assert.Equal(0, BitConverter.ToInt32(preview, preview.Length - 4));
        if (!matchVolume) Assert.Equal(source[80000..88000], preview[80000..88000]);
        else Assert.Equal((short)Math.Round(BitConverter.ToInt16(source, 80000) * Math.Pow(10, -.3)),
            BitConverter.ToInt16(preview, 80000));
        byte[] repeat = new byte[400];
        cursor.Read(repeat);
        Assert.Equal(preview[(loop.Start * 4)..(loop.Start * 4 + 400)], repeat);
    }

    [Fact]
    public async Task CrossfadeUsesTheResampledReturnFrameAndSampleRate()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4005, 40000, 1), Data()));
        var loop = new LoopRegion("Custom", 12001, 24001, RepeatMode.Continuous) { CrossfadeMs = 10 };
        var result = await ConvertSet(request with { CustomLoop = loop });
        Assert.Equal(10001, result.Bank.SplitSample);
        Assert.Equal(20001, result.Pcm.SampleCount);
        byte[] source = tools.Decoded!;
        byte[] encoded = tools.Combined.ToArray();
        Assert.Equal(source[..(19601 * 2)], encoded[..(19601 * 2)]);
        Assert.Equal(source[(10000 * 2)..(10001 * 2)], encoded[^2..]);
        Assert.False(source[(19700 * 2)..(20001 * 2)].SequenceEqual(encoded[(19700 * 2)..]));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task CrossfadeMatchesPlaybackAcrossSplitsAndBufferBoundaries(bool pair, bool full)
    {
        if (!pair) File.WriteAllBytes(request.BankPath, SinglePlaylist());
        // On full repeat the blend straddles the physical split between the two WEMs.
        var loop = new LoopRegion("Loop", full ? 31000 : 12000, 36000, RepeatMode.Continuous)
            { RepeatFromStart = full, CrossfadeMs = 200 };
        var match = new VolumeMatch(-18, -12, -1);
        var fades = new AudioFades(100, 50);
        var result = await ConvertSet(request with { CustomLoop = loop, RepeatFullSong = full && pair,
            IntroId = pair ? 57u : null, Fades = fades, VolumeMatch = match });
        Assert.Equal(36000, result.Pcm.SampleCount);
        Assert.Equal(pair ? loop.Start : loop.ReturnFrame, pair ? result.Bank.SplitSample : result.Bank.SingleFileReturnFrame);
        var cursor = new PreviewCursor(new(tools.Decoded!, 48000, 2, [], null));
        cursor.SetFades(fades);
        cursor.SetVolumeMatch(match);
        cursor.SetRegion(loop);
        byte[] preview = new byte[loop.End * 4];
        for (int offset = 0; offset < preview.Length; offset += 1204)
        {
            var chunk = preview.AsSpan(offset, Math.Min(1204, preview.Length - offset));
            Assert.Equal(chunk.Length, cursor.Read(chunk));
        }
        Assert.Equal(tools.Combined.ToArray(), preview);
        var audition = new byte[(loop.End - loop.ReturnFrame) * 4];
        cursor.SetAudition(true);
        cursor.Read(audition);
        Assert.Equal(preview[(loop.ReturnFrame * 4)..], audition);
    }

    [Fact]
    public async Task SingleFileLoopRejectsUnknownTransitionBeforeDecoding()
    {
        File.WriteAllBytes(request.BankPath, SinglePlaylist(false));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(request with
        {
            IntroId = null, CustomLoop = new("Custom", 12000, 36000, RepeatMode.Continuous)
        }));
        Assert.Null(tools.Decoded);
    }

    [Fact]
    public async Task RejectsInvalidCustomLoopBeforeDecoding()
    {
        var custom = request with { CustomLoop = new("Custom", 100, 200, RepeatMode.Continuous) };
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { IntroId = null }));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { RepeatFullSong = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { CustomLoop = new("Custom", 100, 200, RepeatMode.RepeatOnce) }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ConvertSet(custom with { CustomLoop = new("Custom", 200, 100, RepeatMode.Continuous) }));
        Assert.Null(tools.Decoded);
        Assert.False(Directory.Exists(request.OutputDirectory));
    }

    [Fact]
    public async Task UsesKnownIntroFormatAndActualResamplerTail()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4005, 40000, 1), Data()));
        tools.FrameDelta = 1;
        var result = await ConvertSet();
        Assert.Equal(40000, result.Pcm.SampleRateHz);
        Assert.Equal(1, result.Pcm.Channels);
        Assert.Equal(4005, result.Bank.SplitSample);
        Assert.Equal(40001, result.Pcm.SampleCount);
        Assert.Equal(35996, result.Parts[1].Metadata.SampleCount);
        Assert.Equal(tools.Decoded!, tools.Combined.ToArray());
        Assert.DoesNotContain(result.Bank.Edits, e => e.Field == BankField.InMemoryMediaSize);
    }

    [Fact]
    public async Task SingleSourcePreservesZeroSizeAndUsesAllFrames()
    {
        File.WriteAllBytes(request.BankPath, Pair(streamType: 0));
        var result = await ConvertSet(request with { IntroId = null });
        Assert.Null(result.Bank.SplitSample);
        Assert.Equal(48000, Assert.Single(result.Parts).Metadata.SampleCount);
        Assert.DoesNotContain(result.Bank.Edits, e => e.Field == BankField.InMemoryMediaSize);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("codec")]
    [InlineData("duration")]
    [InlineData("channels")]
    [InlineData("rate")]
    [InlineData("loop")]
    [InlineData("failed")]
    public async Task InvalidSecondOutputNeverPublishesFirst(string fault)
    {
        tools.Fault = fault;
        if (fault == "failed")
            await Assert.ThrowsAsync<IOException>(() => ConvertSet());
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Empty(root.GetDirectories());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    [InlineData(-48000, false)]
    public async Task RefusesInvalidPcm(int delta, bool partial)
    {
        tools.FrameDelta = delta;
        tools.Partial = partial;
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Empty(tools.Combined);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task CancellationDuringEncodingRemovesStagedFiles()
    {
        using var cancel = new CancellationTokenSource();
        tools.Cancel = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConvertSet(token: cancel.Token));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task RejectsUnsafeOutputAndMissingExecutables()
    {
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = request.ReplacementPath }));
        string parent = root.CreateSubdirectory("Extracted").FullName;
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = Path.Combine(parent, "set") }));
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = Path.Combine(root.FullName, "Paks") }));
        Assert.Null(tools.Decoded);
        await Assert.ThrowsAsync<FileNotFoundException>(() => ReplacementConverter.ConvertAsync(
            request with { FfmpegPath = Path.Combine(root.FullName, "missing.exe") }));
        Assert.Single(root.GetDirectories());
    }

    [Fact]
    public async Task ConflictingOriginalFormatsPreventConversion()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4806, 48000), Data()));
        File.WriteAllBytes(Path.Combine(root.FullName, "58.wem"), Riff(Format(22050, 44100), Data()));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Contains("different audio formats", error.Message);
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task OriginalWithSampleLoopIsNotSilentlyReplaced()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4806, 48000), Sampler(0, 48), Data()));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Contains("sample loop", error.Message);
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task UnsupportedRouteRejectedBeforeDecode()
    {
        File.WriteAllBytes(request.BankPath, Pair(streamType: 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }
}

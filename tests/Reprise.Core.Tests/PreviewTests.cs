using System.Security.Cryptography;
using System.Text.Json;

namespace Reprise.Core.Tests;

public sealed class PreviewTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Preview-");
    public void Dispose() => root.Delete(recursive: true);

    private static PreviewCursor Cursor(RepeatMode mode)
    {
        byte[] samples = Enumerable.Range(0, 6).SelectMany(i => BitConverter.GetBytes((short)i)).ToArray();
        var cursor = new PreviewCursor(new(samples, 48000, 1, [], null));
        cursor.SetRegion(new("Test", 2, 4, mode));
        return cursor;
    }

    private static short[] Read(PreviewCursor cursor, int frames)
    {
        var buffer = new byte[frames * 2];
        int count = cursor.Read(buffer);
        return Enumerable.Range(0, count / 2).Select(i => BitConverter.ToInt16(buffer, 2 * i)).ToArray();
    }

    [Theory]
    [InlineData(true, 150, 150, 200)]
    [InlineData(false, 150, 100, 150)]
    [InlineData(true, -1, 0, 200)]
    [InlineData(true, 200, 199, 200)]
    [InlineData(false, 100, 100, 101)]
    [InlineData(false, 301, 100, 300)]
    public void MovingOnePointPreservesTheOtherAndKeepsAnAudibleFrame(bool start, int target, int a, int b)
    {
        var preset = new LoopRegion("Game loop", 100, 200, RepeatMode.Continuous);
        var moved = preset.MovePoint(start, target, 300);
        Assert.Equal((a, b), (moved.Start, moved.End));
        Assert.Equal((100, 200), (preset.Start, preset.End));
    }

    [Fact]
    public void GameFoldersIsolateExportsAndOnlyReadConfigPresets()
    {
        string path = root.FullName;
        string config = Directory.CreateDirectory(GameFolders.Config(path, "Sample")).FullName;
        Assert.Equal(Path.Combine(path, "Config", "Sample"), config);
        Assert.Equal(Path.Combine(path, "Output", "Sample"), GameFolders.Output(path, "", "Sample"));
        Assert.Equal(Path.Combine(path, "Other"), GameFolders.Output(path, path, "Other"));
        Assert.Throws<InvalidDataException>(() => GameFolders.Config(path, ".."));
        Assert.Throws<InvalidDataException>(() => GameFolders.Output(path, "", "../escape"));
        Assert.Throws<IOException>(() => GameFolders.Output(path, Path.Combine(path, "Paks"), "Sample"));
        string legacy = Directory.CreateDirectory(Path.Combine(path, "Profiles")).FullName;
        const string json = """{"schemaVersion":1,"game":"Sample","titles":{"1":"Title"}}""";
        File.WriteAllText(Path.Combine(config, "preset.json"), json);
        string community = Path.Combine(path, "Config", "community.json");
        File.WriteAllText(community, json);
        File.WriteAllText(Path.Combine(legacy, "preset.json"), json);
        File.WriteAllText(Path.Combine(legacy, "other.json"), json);
        string nested = Path.Combine(path, "src", "Reprise.Desktop", "bin", "Release", "net10.0", "win-x64");
        Assert.Equal(nested, GameFolders.ApplicationRoot(nested));
        File.WriteAllText(Path.Combine(path, "Reprise.slnx"), "");
        string appRoot = GameFolders.ApplicationRoot(nested);
        Assert.Equal(path, appRoot);
        var presets = SetupDiscovery.Presets(appRoot);
        Assert.Empty(presets.Errors);
        Assert.Equal([community, Path.Combine(config, "preset.json")],
            presets.Profiles.Select(p => p.Path));
    }

    [Fact]
    public void DiscoveryFiltersProfilesAndRetainsCustomCatalogsForSameGame()
    {
        string path = root.FullName;
        Assert.Empty(SetupDiscovery.Profiles(Path.Combine(path, "absent")).Profiles);
        foreach (var file in new[] { "second.JSON", "first.json" })
            File.WriteAllText(Path.Combine(path, file), """{"schemaVersion":1,"game":"Sample","titles":{"1":"Title"}}""");
        File.WriteAllText(Path.Combine(path, "broken.json"), "{");
        File.WriteAllText(Path.Combine(path, "invalid.json"), """{"schemaVersion":1,"game":"","titles":{}}""");
        File.WriteAllText(Path.Combine(path, "ignored.txt"), "not a profile");
        var result = SetupDiscovery.Profiles(path);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(2, result.Profiles.Count);
        Assert.EndsWith("first.json", result.Profiles[0].Path);
        Assert.All(result.Profiles, p => Assert.Equal("Sample", p.Game));
    }

    [Fact]
    public void DiscoveryUsesExplicitSearchOrderAndLatestAuthoringVersion()
    {
        string path = root.FullName;
        string ffmpeg = Path.Combine(path, "ffmpeg.exe");
        File.WriteAllText(ffmpeg, "never execute");
        foreach (string version in new[] { "2024.1.9", "2024.1.10" })
        {
            string bin = Path.Combine(path, "Wwise " + version, "Authoring", "x64", "Release", "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "WwiseConsole.exe"), "");
        }
        var result = SetupDiscovery.FindTools([".", path], [path]);
        Assert.Equal(ffmpeg, result.Ffmpeg);
        Assert.Null(result.Vgmstream);
        Assert.Contains("2024.1.10", result.Console);
    }

    [Fact]
    public void LoopUsesExclusiveEndWithinAndBetweenBuffers()
    {
        var cursor = Cursor(RepeatMode.Continuous);
        Assert.Equal(new short[] { 0, 1, 2, 3 }, Read(cursor, 4));
        Assert.Equal(new short[] { 2, 3, 2, 3, 2 }, Read(cursor, 5));
        cursor.Seek(5);
        Assert.Equal(new short[] { 5 }, Read(cursor, 10));
        cursor.Seek(0);
        cursor.SetRegion(new("Last", 5, 6, RepeatMode.Continuous));
        Assert.Equal(new short[] { 0, 1, 2, 3, 4, 5, 5, 5 }, Read(cursor, 8));
    }

    [Fact]
    public void AuditionOfShortLoopsPreservesRepeatCountAndResetsOnSeekOrModeChange()
    {
        var cursor = Cursor(RepeatMode.RepeatOnce);
        Assert.Equal<short>([0, 1, 2, 3, 2], Read(cursor, 5));
        cursor.SetAudition(true);
        Assert.Equal<short>([2, 3, 2, 3, 2], Read(cursor, 5));
        cursor.SetAudition(false);
        Assert.Equal(3, cursor.Position);
        Assert.Equal<short>([3, 4, 5], Read(cursor, 10));
        cursor.SetAudition(true);
        cursor.SetRegion(new("Changed", 1, 2, RepeatMode.Continuous));
        Assert.Equal<short>([1, 1, 1], Read(cursor, 3));
        cursor.Seek(3);
        Assert.False(cursor.Auditioning);
        Assert.Equal<short>([3, 4, 5], Read(cursor, 5));
        cursor.SetAudition(true);
        cursor.SetRegion(new("Off", 1, 2, RepeatMode.Off));
        Assert.False(cursor.Auditioning);
        Assert.Throws<InvalidOperationException>(() => cursor.SetAudition(true));
    }

    [Theory]
    [InlineData(false, 5000)]
    [InlineData(true, 0)]
    public void LongAuditionIncludesExactSeamAndSeparatesExcerptsAcrossBuffers(bool full, int expectedReturn)
    {
        const int rate = 8000, end = 48000, side = 2 * rate;
        byte[] pcm = Enumerable.Range(0, end + 3).SelectMany(i => BitConverter.GetBytes((short)(i % 20000))).ToArray();
        var original = pcm.ToArray();
        var cursor = new PreviewCursor(new(pcm, rate, 1, [], null));
        cursor.SetRegion(new("Loop", 5000, end, RepeatMode.Continuous) { RepeatFromStart = full });
        cursor.Seek(42);
        cursor.SetAudition(true);
        Assert.Equal(end - side, cursor.Position);
        var before = Read(cursor, side);
        Assert.Equal(0, before[0]);
        Assert.Equal((end - 1) % 20000, before[^1]);
        Assert.Equal(expectedReturn, cursor.Position);
        var after = Read(cursor, side + 1);
        Assert.Equal(expectedReturn, after[0]);
        Assert.Equal(expectedReturn + 1, after[1]);
        Assert.Equal(0, after[side - 1]);
        Assert.Equal(0, after[side]);
        Assert.All(Read(cursor, rate / 4 - 1), sample => Assert.Equal(0, sample));
        Assert.Equal(end - side, cursor.Position);
        cursor.SetAudition(false);
        Assert.Equal(42, cursor.Position);
        Assert.Equal(original, pcm);
    }

    [Fact]
    public void AuditionRespectsFadesAndCompleteStereoFrames()
    {
        short[] samples = [100, -100, 200, -200, 300, -300];
        var pcm = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        var cursor = new PreviewCursor(new(pcm, 8000, 2, [], null));
        cursor.SetRegion(new("Loop", 1, 3, RepeatMode.Continuous));
        cursor.SetFades(new(0, .25m));
        cursor.SetAudition(true);
        var output = new byte[13];
        Assert.Equal(12, cursor.Read(output));
        Assert.Equal<short>([200, -200, 0, 0, 200, -200],
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(output.AsSpan(0, 12)).ToArray());
    }

    [Fact]
    public void OnceRepeatsOnlySelectedPartThenPlaysTail()
    {
        var cursor = Cursor(RepeatMode.RepeatOnce);
        Assert.Equal(new short[] { 0, 1, 2, 3, 2, 3, 4, 5 }, Read(cursor, 12));
        Assert.Empty(Read(cursor, 4));
        cursor.Seek(3);
        Assert.Equal(new short[] { 3, 2, 3, 4, 5 }, Read(cursor, 6));
        Assert.Equal(new short[] { 0, 1, 2, 3, 4, 5 }, Read(Cursor(RepeatMode.Off), 8));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(4, 4)]
    [InlineData(3, 2)]
    [InlineData(0, 7)]
    public void InvalidLoopDoesNotChangeCurrentRegion(int start, int end)
    {
        var cursor = Cursor(RepeatMode.Continuous);
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.SetRegion(new("Bad", start, end, RepeatMode.Off)));
        Assert.Equal(new short[] { 0, 1, 2, 3, 2 }, Read(cursor, 5));
    }

    [Fact]
    public void CombinedSetPreservesSamplesAndLoopsBackToEitherBoundary()
    {
        var intro = new PreviewAudio([1, 0, 2, 0], 8000, 1, [], null);
        var theme = new PreviewAudio([3, 0, 4, 0, 5, 0], 8000, 1, [], null);
        var clip = PreviewAudio.Join(intro, theme, 0.25, default);
        Assert.Equal(5, clip.Frames);
        var cursor = new PreviewCursor(clip);
        cursor.SetRegion(new("Theme", intro.Frames, clip.Frames, RepeatMode.Continuous));
        Assert.Equal(new short[] { 1, 2, 3, 4, 5, 3, 4 }, Read(cursor, 7));
        cursor.Seek(0);
        cursor.SetRegion(new("Full", 0, clip.Frames, RepeatMode.Continuous));
        Assert.Equal(new short[] { 1, 2, 3, 4, 5, 1, 2 }, Read(cursor, 7));
        Assert.Throws<InvalidDataException>(() => PreviewAudio.Join(intro, theme, 1, default));
        Assert.Throws<InvalidDataException>(() => PreviewAudio.Join(intro, theme with { Rate = 16000 }, .25, default));
    }

    [Fact]
    public async Task OriginalPcmIsReadOnlyAndWaveformUsesBothChannels()
    {
        string file = Path.Combine(root.FullName, "57.wem");
        var bytes = WemFixture.Pcm();
        bytes[^1] = 128;
        File.WriteAllBytes(file, bytes);
        var clip = await PreviewAudio.LoadAsync(file, "", "", default);
        Assert.Equal(2, clip.Frames);
        Assert.Equal(0, clip.Envelope[0]);
        Assert.InRange(clip.Envelope[1], .70f, .71f);
        Assert.Equal(bytes[^8..], clip.Pcm);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PreviewAudio.LoadAsync(file, "", "", new CancellationToken(true)));
    }

    [Fact]
    public async Task EmbeddedLoopAndInvalidDecodedInputAreDistinguished()
    {
        string file = Path.Combine(root.FullName, "57.wem");
        var bytes = WemFixture.Pcm();
        File.WriteAllBytes(file, WemFixture.Riff(bytes[12..], WemFixture.Sampler(0, 1)));
        var clip = await PreviewAudio.LoadAsync(file, "", "", default);
        Assert.Equal(new WemLoop(0, 2), clip.FileLoop);
        File.WriteAllBytes(file, bytes[..^1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => PreviewAudio.LoadAsync(file, "", "", default));
    }

    [Fact]
    public async Task ProfileNamesAreOptionalAndPairIsScopedToMatchingBank()
    {
        string bank = Path.Combine(root.FullName, "music.bnk");
        byte[] source = MusicFixture.Pair();
        File.WriteAllBytes(bank, source);
        File.WriteAllBytes(Path.Combine(root.FullName, "58.wav"), WemFixture.Pcm());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), WemFixture.Pcm());
        var generic = await GameLibrary.ScanAsync(root.FullName, null);
        Assert.All(generic.Tracks, item => Assert.Null(item.IntroId));
        var profile = new GameProfile(1, "Test", new() { [58] = "Theme" },
            Convert.ToHexString(SHA256.HashData(source)), [new(57, 58, "Suite")]);
        string json = Path.Combine(root.FullName, "profile.json");
        File.WriteAllText(json, JsonSerializer.Serialize(profile));
        var named = await GameLibrary.ScanAsync(root.FullName, GameProfile.Load(json, "Test"));
        var theme = named.Tracks.Single(t => t.Id == 58);
        Assert.Equal("Theme", theme.Title);
        Assert.Equal("Suite", theme.SetName);
        Assert.EndsWith("58.wav", theme.AudioPath);
        Assert.Equal(57u, theme.IntroId);
        Assert.Equal(100.125, theme.IntroMs);
        Assert.Equal("Track 57", named.Tracks.Single(t => t.Id == 57).Title);
        Assert.False(theme.CanPackage);
        Assert.Throws<InvalidDataException>(() => GameProfile.Load(json, "Other"));
        var wrong = await GameLibrary.ScanAsync(root.FullName, profile with { BankSha256 = new string('0', 64) });
        Assert.Single(wrong.Warnings);
        Assert.All(wrong.Tracks, t => Assert.Null(t.IntroId));
    }

    [Theory]
    [InlineData(false, 2, 3)]
    [InlineData(true, 0, 1)]
    public void ContinuousRepeatChoiceKeepsSplitButChangesReturn(bool full, short first, short second)
    {
        var cursor = Cursor(RepeatMode.Continuous);
        var region = new LoopRegion("Intro", 2, 4, RepeatMode.Continuous) { RepeatFromStart = full };
        cursor.SetRegion(region);
        Assert.Equal(new short[] { 0, 1, 2, 3, first, second }, Read(cursor, 6));
        Assert.Equal(2, region.Start);
    }

    [Fact]
    public void FadePreviewIsLinearSeekableAndLeavesOriginalSamplesUntouched()
    {
        byte[] input = Enumerable.Repeat((short)1200, 8).SelectMany(BitConverter.GetBytes).ToArray();
        var cursor = new PreviewCursor(new(input, 1000, 1, [], null));
        cursor.SetFades(new(4, 3));
        Assert.Equal(new short[] { 0, 400, 800, 1200, 1200, 1200, 600, 0 }, Read(cursor, 8));
        cursor.Seek(6);
        Assert.Equal(new short[] { 600, 0 }, Read(cursor, 2));
        cursor.SetFades(default);
        cursor.Seek(0);
        Assert.All(Read(cursor, 8), sample => Assert.Equal(1200, sample));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.SetFades(new(-1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.SetFades(new(0, 60001)));
    }

    [Fact]
    public void LongFadesClampAndMultiplyWhenTheyOverlap()
    {
        byte[] input = Enumerable.Repeat((short)1200, 3).SelectMany(BitConverter.GetBytes).ToArray();
        var cursor = new PreviewCursor(new(input, 48000, 1, [], null));
        cursor.SetFades(new(1000, 1000));
        Assert.Equal(new short[] { 0, 300, 0 }, Read(cursor, 3));
    }

    [Fact]
    public async Task MissingOriginalReportsFileAndScanFolderUntilRescanned()
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "mus.bnk"), MusicFixture.Pair());
        var library = await GameLibrary.ScanAsync(root.FullName, null);
        var missing = library.Tracks.Single(t => t.Id == 58);
        Assert.Contains("58.wem", missing.Issue);
        Assert.Contains(root.FullName, missing.Issue);
        var media = root.CreateSubdirectory("Media");
        File.WriteAllBytes(Path.Combine(media.FullName, "58.wem"), WemFixture.Pcm());
        var updated = await GameLibrary.ScanAsync(root.FullName, null);
        Assert.Null(updated.Tracks.Single(t => t.Id == 58).Issue);
    }

    [Fact]
    public async Task DuplicateLooseMediaAreNotChosenByAccident()
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), WemFixture.Pcm());
        File.WriteAllBytes(Path.Combine(root.FullName, "0057.WEM"), WemFixture.Pcm());
        var track = Assert.Single((await GameLibrary.ScanAsync(root.FullName, null)).Tracks);
        Assert.Null(track.AudioPath);
        Assert.NotNull(track.Issue);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"game":"Test","titles":{}}""")]
    [InlineData("""{"schemaVersion":1,"game":"Test","titles":{"0":"Unknown"}}""")]
    [InlineData("""{"schemaVersion":1,"game":"Test","titles":{},"pairs":[{"introId":1,"themeId":2}]}""")]
    public void RefusesBadProfile(string content)
    {
        string json = Path.Combine(root.FullName, "test.json");
        File.WriteAllText(json, content);
        Assert.Throws<InvalidDataException>(() => GameProfile.Load(json, "Test"));
    }
}

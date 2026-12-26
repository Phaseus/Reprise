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

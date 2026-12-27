using System.Text.Json;

namespace Reprise.Core.Tests;

public sealed class GameProfileTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Profiles-");
    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task ShareableCopyRoundTripsAndAppearsInPresets()
    {
        var profile = new GameProfile(1, "Example", new() { [1] = "Opening", [uint.MaxValue] = "Café" },
            new string('B', 64), [new(1, uint.MaxValue, "Stage")], "Community list");
        var path = Path.Combine(Directory.CreateDirectory(GameFolders.Config(root.FullName, profile.Game)).FullName, "custom.json");
        await profile.SaveCopyAsync(path);
        var catalog = SetupDiscovery.Presets(root.FullName);
        Assert.Empty(catalog.Errors);
        Assert.Equal(new ProfileOption("Example", path), Assert.Single(catalog.Profiles));
        string json = File.ReadAllText(path);
        Assert.DoesNotContain(root.Name, json);
        Assert.Equal(profile.ToJson(), GameProfile.ParseJson(json).ToJson());
        Assert.Equal(json, GameProfile.Load(path, "Example").ToJson());
        Assert.Equal(json, GameProfile.OpenForEditing(path).ToJson());
    }

    [Fact]
    public async Task TitlesOnlyCopyOmitsUnusedFieldsAndProtectsExistingFile()
    {
        var profile = new GameProfile(1, "Another game", new() { [92] = "Intro" });
        string path = Path.Combine(root.FullName, "shared.json");
        await profile.SaveCopyAsync(path);
        var original = File.ReadAllText(path);
        Assert.DoesNotContain("bankSha256", original);
        Assert.DoesNotContain("pairs", original);
        await Assert.ThrowsAsync<IOException>(() => (profile with { Game = "Changed" }).SaveCopyAsync(path));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Single(root.GetFiles());
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"game":"Test","titles":{"1":"a","1":"b"}}""")]
    [InlineData("""{"schemaVersion":1,"game":"Test","titles":{},"assets":"private"}""")]
    [InlineData("""{"schemaVersion":1,"game":"Test","titles":{},"pairs":[{"introId":1,"themeId":2,"path":"private"}]}""")]
    public void RefusesDuplicateAndUnrecognizedEditorFields(string json) =>
        Assert.Throws<JsonException>(() => GameProfile.ParseJson(json));

    [Fact]
    public async Task InvalidOrCancelledProfilesNeverPublish()
    {
        var profile = new GameProfile(1, "Another game", new());
        string path = Path.Combine(root.FullName, "custom.json");
        await Assert.ThrowsAsync<InvalidDataException>(() => (profile with { BankSha256 = "bad" }).SaveCopyAsync(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => (profile with
        {
            Pairs = [new(1, 2), new(2, 3)], BankSha256 = new string('A', 64)
        }).SaveCopyAsync(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.SaveCopyAsync(Path.Combine(root.FullName, "Reprise.local.json")));
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.SaveCopyAsync(Path.Combine(root.FullName, "config.wem")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => profile.SaveCopyAsync(path, new CancellationToken(true)));
        Assert.Throws<InvalidDataException>(() => GameProfile.ParseJson(new string(' ', 4194305)));
        Assert.Empty(root.GetFiles());
    }
}

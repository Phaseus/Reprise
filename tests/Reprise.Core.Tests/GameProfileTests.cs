using System.Text.Json;

namespace Reprise.Core.Tests;

public sealed class GameProfileTests : IDisposable
{
    [Fact]
    public void CategoryHeadersMergeAndUnassignedTitlesStayUnassigned()
    {
        var profile = GameProfile.ParseJson("""
            {"schemaVersion":1,"game":"Example","titles":{"1":"A","2":"B","3":"C"},
             "categories":[{"name":" Custom ","ids":[1]},{"name":"custom","ids":[1,2]}]}
            """);
        var category = Assert.Single(profile.Categories!);
        Assert.Equal("Custom", category.Name);
        Assert.Equal(new uint[] { 1, 2 }, category.Ids);
        Assert.Equal(profile.ToJson(), GameProfile.ParseJson(profile.ToJson()).ToJson());
        var shared = profile with { Categories = [category, new("Other", [2])] };
        Assert.Equal("Custom\nOther", GameProfile.ParseJson(shared.ToJson()).CategoryIndex()[2]);
        Assert.Throws<InvalidDataException>(() => (profile with
            { Categories = [new("Other", [4])] }).ToJson());
    }

    [Fact]
    public void ExactCategoriesCombineWithSearchWithoutMatchingOtherTitles()
    {
        static LibraryTrack Sound(uint id, string title, string category) =>
            new(id, title, null, null, null, null, null, false, null) { Category = category };
        LibraryTrack[] tracks = [Sound(1, "Theme", "Music"), Sound(2, "sfx_goal_music", "SFX"),
            Sound(3, "Goal", "Custom Voices"), Sound(4, "Intro", "Music Extras")];
        Assert.Equal([tracks[0]], GameLibrary.Filter(tracks, ["music"], "music"));
        Assert.Equal([tracks[0], tracks[2]], GameLibrary.Filter(tracks, ["Music", "Custom Voices"], ""));
        Assert.Equal([tracks[2]], GameLibrary.Filter(tracks, ["Music", "Custom Voices"], "goal"));
        Assert.Equal([tracks[1], tracks[2]], GameLibrary.Filter(tracks, [], "goal"));
        Assert.Same(tracks, GameLibrary.Filter(tracks, [], ""));
        var shared = Sound(5, "Dubu", "Voices\nVisual Novel");
        Assert.Equal([shared], GameLibrary.Filter([shared], ["Visual Novel"], ""));
        Assert.Equal([shared], GameLibrary.Filter([shared], ["Voices", "Visual Novel"], ""));
    }

    [Fact]
    public async Task VisualNovelIncludesExclusiveAndSharedLinesEvenWhenAudioIsMissing()
    {
        var profile = new GameProfile(1, "Example", new() { [1] = "Dubu", [2] = "Asher", [3] = "Other" },
            Categories: [new("Voices", [1, 3]), new("Visual Novel", [1, 2])]);
        File.WriteAllBytes(Path.Combine(root.FullName, "1.wem"), []);
        var tracks = (await GameLibrary.ScanAsync(root.FullName, profile)).Tracks;
        Assert.Equal(1u, Assert.Single(GameLibrary.Filter(tracks, [], "")).Id);
        foreach (bool all in new[] { false, true })
        {
            var novel = GameLibrary.Filter(tracks, ["Visual Novel"], "", all);
            Assert.Equal(2, novel.Count);
            Assert.Contains(novel, t => t.Id == 2 && t.CatalogOnly && t.AudioPath == null);
        }
        string[] both = ["Voices", "Visual Novel"];
        Assert.Equal(3, GameLibrary.Filter(tracks, both, "").Count);
        Assert.Equal(1u, Assert.Single(GameLibrary.Filter(tracks, both, "", true)).Id);
    }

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

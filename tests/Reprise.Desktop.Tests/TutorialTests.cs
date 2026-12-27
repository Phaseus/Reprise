using System.Text.Json;
using Reprise.Core;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace Reprise.Desktop.Tests;

public sealed class TutorialTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Tutorial-");
    private string SettingsPath => Path.Combine(root.FullName, "Reprise.local.json");
    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void FirstLaunchIsRememberedEvenBeforeAddingAGame()
    {
        Assert.Null(Preferences.Read(SettingsPath));
        new Preferences(null, []).Save(SettingsPath, overwrite: false);
        Assert.Empty(Preferences.Read(SettingsPath)!.Games);
    }

    [Fact]
    public void WelcomeCannotOverwriteGamesSavedByAnotherInstance()
    {
        GameSettings game = new("Example", root.FullName, "", "", "", "", "");
        new Preferences(game.Name, [game]).Save(SettingsPath);
        var before = File.ReadAllBytes(SettingsPath);
        Assert.Throws<IOException>(() => new Preferences(null, []).Save(SettingsPath, overwrite: false));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.Equal(game, Assert.Single(Preferences.Read(SettingsPath)!.Games));
        Assert.Empty(root.GetFiles("*.tmp"));
    }

    [Fact]
    public void DamagedPreferencesAreNotMistakenForFirstLaunch()
    {
        File.WriteAllText(SettingsPath, "{");
        Assert.Throws<JsonException>(() => Preferences.Read(SettingsPath));
        Assert.Equal("{", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void ReconcilerShortcutRequiresASupportedBankAndCanBeSkipped()
    {
        using var model = new Workspace();
        var tutorial = new Tutorial(model);
        tutorial.Start(TutorialTopic.Reconcile);
        Assert.Equal(TutorialTopic.Reconcile, tutorial.Target);
        Assert.False(tutorial.CanAct);
        tutorial.Next();
        Assert.False(tutorial.Active);
        tutorial.Start();
        Assert.Equal(TutorialTopic.Setup, tutorial.Current.Topic);
    }

    [Fact]
    public void ReconcilerGuideTracksConflictsAndLinkedChoicesInBothDirections()
    {
        MusicOption[] options =
        [
            new(10, "a.pak", "one", 500, 20, true),
            new(20, "a.pak", "two", 500, 10, true),
            new(20, "b.pak", "three", 500, null, false)
        ];
        Dictionary<uint, string> choices = [];
        Assert.StartsWith("1 of 3", ReconcilerGuide.Describe(null, choices));
        Assert.Contains("Choices left: 2", ReconcilerGuide.Describe(options, choices));
        choices[10] = "a.pak";
        choices[20] = "b.pak";
        Assert.Contains("10.wem and 20.wem", ReconcilerGuide.Describe(options, choices));
        choices[20] = "a.pak";
        Assert.StartsWith("3 of 3", ReconcilerGuide.Describe(options, choices));
        choices.Remove(20);
        Assert.StartsWith("2 of 3", ReconcilerGuide.Describe(options, choices));
    }

    [Fact]
    public void CanSkipBacktrackFinishAndReopenWithoutAssets()
    {
        using var model = new Workspace();
        var tutorial = new Tutorial(model);
        Assert.False(tutorial.Active);
        tutorial.Start();
        tutorial.Back();
        Assert.Equal(TutorialTopic.Setup, tutorial.Current.Topic);
        tutorial.Index = -1;
        Assert.Equal(0, tutorial.Index);
        tutorial.Index = tutorial.Lessons.Count - 1;
        Assert.False(tutorial.CanAct);
        tutorial.Back();
        Assert.True(tutorial.CanGoBack);
        tutorial.End();
        Assert.False(tutorial.Active);
        tutorial.Start();
        foreach (var topic in Enum.GetValues<TutorialTopic>())
        {
            Assert.True(tutorial.Active);
            Assert.Equal(topic, tutorial.Current.Topic);
            Assert.DoesNotContain("Omega Strikers", tutorial.Current.Instructions);
            Assert.False(string.IsNullOrWhiteSpace(tutorial.ActionText));
            Assert.Equal(topic is TutorialTopic.Titles or TutorialTopic.Categories or TutorialTopic.Pairs
                or TutorialTopic.Save, tutorial.Current.UsesConfigEditor);
            tutorial.Next();
        }
        Assert.False(tutorial.Active);
        Assert.Null(model.Game);
        Assert.False(model.HasAudio);
    }

    [Fact]
    public void SavingDuringTheGuidePointsToTheNewCopyWithoutApplyingIt()
    {
        using var model = new Workspace();
        var tutorial = new Tutorial(model);
        tutorial.Start();
        tutorial.Index = tutorial.Lessons.ToList().FindIndex(step => step.Topic == TutorialTopic.Save);
        tutorial.ProfileSaved(Path.Combine(root.FullName, "MyGame.json"));
        Assert.Equal(TutorialTopic.Apply, tutorial.Current.Topic);
        Assert.Equal("Choose MyGame.json", tutorial.Feedback);
        Assert.Equal("Add game", tutorial.ActionText);
        Assert.Null(model.Game);
        tutorial.End();
        tutorial.Start();
        tutorial.Index = tutorial.Lessons.ToList().FindIndex(step => step.Topic == TutorialTopic.Apply);
        Assert.DoesNotContain("MyGame.json", tutorial.Feedback);
    }

    [Fact]
    public async Task StandaloneLoopLessonTracksTheLiveRegionAndPreservesItOnExit()
    {
        using var model = new Workspace();
        var tutorial = new Tutorial(model);
        tutorial.Start();
        tutorial.Index = tutorial.Lessons.ToList().FindIndex(step => step.Topic == TutorialTopic.Loop);
        Assert.Equal("Import audio", tutorial.ActionText);
        string path = Path.Combine(root.FullName, "preview.wav");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            const int rate = 8000;
            const int bytes = rate * 4 * sizeof(short);
            writer.Write("RIFF"u8);
            writer.Write(36 + bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * sizeof(short));
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(bytes);
            writer.Write(new byte[bytes]);
        }
        await model.ImportAsync(path);
        Assert.True(model.HasAudio, model.Status);
        Assert.Equal("Show loop editor", tutorial.ActionText);
        model.EditTimes("0:01.000", "0:03.000");
        Assert.Contains("0:01.000", tutorial.Feedback);
        Assert.Contains("0:03.000", tutorial.Feedback);
        var loop = model.Region;
        Assert.Equal(RepeatMode.Continuous, loop.Mode);
        tutorial.Next();
        tutorial.End();
        Assert.Equal(loop, model.Region);
        Assert.Equal(path, model.ActivePath);
        Assert.False(model.CanExport);
    }
}

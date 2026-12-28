using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Projects-");
    private string Bank => Path.Combine(root.FullName, "mus.bnk");
    private string Wave => Path.Combine(root.FullName, "song.wav");
    private string Output => Path.Combine(root.FullName, "Game");
    private string Projects => Path.Combine(Output, "Projects");
    private readonly Workspace model = new();
    private readonly LibraryTrack[] tracks;

    public ProjectTests()
    {
        File.WriteAllText(Bank, "synthetic bank");
        using var wave = File.Create(Wave);
        ConversionPcm.WriteHeader(wave, 1, 48000, 9600);
        wave.Write(new byte[9600]);
        tracks = [new(1, "One", Wave, Bank, null, null, null, true, null),
                  new(2, "Two", Wave, Bank, null, null, null, true, null)];
        model.SetLibrary(new("Game", root.FullName, "", root.FullName, "", "", ""), tracks, []);
    }

    [Fact]
    public async Task PendingChangesClearWhenEditsMatchTheOpenedProject()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AddRegion();
        Assert.True(model.HasUnsavedChanges);
        model.DeleteRegion();
        Assert.False(model.HasUnsavedChanges);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.Equal($"Reprise v{typeof(Workspace).Assembly.GetName().Version!.ToString(3)} - Mix", model.WindowTitle);
        model.ModifiedOnly = true;
        model.FadeInMs = 30;
        model.SelectRegion(0);
        model.FadeInMs = 10;
        Assert.True(model.HasUnsavedChanges);
        model.SelectRegion(1);
        Assert.False(model.HasUnsavedChanges);
        Assert.Single(model.Filtered);
        await model.RevertAsync();
        Assert.True(model.HasUnsavedChanges);
        Assert.Empty(model.Filtered);
    }

    [Fact]
    public async Task ModifiedOnlyTracksEditsAndCombinesWithSearchAndCategories()
    {
        model.SetLibrary(model.Game!, tracks, ["Other"]);
        await model.SelectTrackAsync(tracks[0]);
        model.ModifiedOnly = true;
        Assert.Empty(model.Filtered);
        model.FadeInMs = 10;
        Assert.Equal(tracks[0], Assert.Single(model.Filtered));
        model.FadeInMs = 0;
        Assert.Empty(model.Filtered);
        model.SetFull(true);
        Assert.Single(model.Filtered);
        model.SetFull(false);
        Assert.Empty(model.Filtered);
        model.AddRegion();
        model.Query = "Two";
        Assert.Empty(model.Filtered);
        model.Query = "";
        model.Categories.Single(c => c.Name == "Other").Selected = true;
        Assert.Empty(model.Filtered);
        model.ClearCategories();
        Assert.Equal(tracks[0], Assert.Single(model.Filtered));
        await model.RevertAsync();
        Assert.Empty(model.Filtered);
        await model.ImportAsync(Wave);
        Assert.Single(model.Filtered);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2), "Saved.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.False(model.HasUnsavedChanges);
        Assert.Equal(tracks[1], Assert.Single(model.Filtered));
        Assert.True(await model.NewProjectAsync(() => Task.FromResult(true)));
        Assert.Equal(tracks, model.Filtered);
    }

    [Fact]
    public async Task ListsSavedTargetsAndPakEntriesWithoutChangingActiveEdits()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.FadeInMs = 20;
        Directory.CreateDirectory(Projects);
        string project = Path.Combine(Projects, "pair.reprise");
        await ModProject.WriteAsync(project, "bank", "", [new(2, 1, Wave, 0, [], false, default)], default);
        string pak = Path.Combine(Output, "pair.pak");
        await using (var stream = File.Create(pak))
        {
            using var payload = new MemoryStream([1, 2, 3]);
            await PakV3.WriteAsync(stream, OmegaStrikersPackage.Mount,
                [new("Event/mus.bnk", payload), new("Media/2.wem", payload), new("Media/99.wem", payload)], default);
        }
        await model.RefreshProjectsAsync();
        Task<string[]> Inspect(string path) =>
            model.ProjectFilesAsync(model.Projects.Single(p => p.FilePath == path), default);
        Assert.Equal(["1.wem   ·   One", "2.wem   ·   Two"], await Inspect(project));
        Assert.Equal(["Event/mus.bnk", "Media/2.wem   ·   Two", "Media/99.wem"], await Inspect(pak));
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal(20, model.FadeInMs);
        Assert.Equal(tracks[0], model.Selected);
        File.WriteAllText(pak, "truncated");
        await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(pak));
        var bytes = File.ReadAllBytes(project);
        bytes[12] ^= 1;
        File.WriteAllBytes(project, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(project));
    }

    [Fact]
    public async Task RevertingIndividualIntroPreservesSetAndAllowsSave()
    {
        var theme = tracks[1] with { IntroId = 1, IntroMs = 100, SetName = "Pair" };
        model.SetLibrary(model.Game!, [tracks[0], theme], []);
        await model.SelectTrackAsync(tracks[0]);
        await model.ImportAsync(Wave);
        await model.OpenSetAsync();
        model.FadeInMs = 5;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => model.SaveProjectAsync("Conflict"));
        Assert.Contains("Revert track", error.Message);
        await model.SelectTrackAsync(tracks[0]);
        Assert.True(model.CanRevert);
        await model.RevertAsync();
        Assert.False(model.CanRevert);
        Assert.False(model.HasReplacement);
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal(1u, Assert.Single(model.ExportItems()).Edit.IntroId);
        await model.OpenSetAsync();
        Assert.Equal(5, model.FadeInMs);
        var path = await ModProject.SaveAsync(new(Bank, root.FullName, "", "", ""),
            [model.ExportItems().Single().Edit], Output, "Pair", default, await ModProject.HashAsync(Bank, default));
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(Wave));
    }

    public void Dispose()
    {
        model.Dispose();
        root.Delete(true);
    }

    [Fact]
    public async Task ListsSameNamedArchivesAndProjectsIndependentlyNewestFirstWithoutRecursiveScan()
    {
        await model.RefreshProjectsAsync();
        Assert.Empty(model.Projects);
        Assert.False(Directory.Exists(Output));
        Directory.CreateDirectory(Projects);
        File.WriteAllText(Path.Combine(Projects, "draft.reprise"), "draft");
        File.WriteAllBytes(Path.Combine(Output, "draft.pak"), new byte[2048]);
        File.WriteAllText(Path.Combine(Output, "older.reprise"), "legacy");
        File.WriteAllText(Path.Combine(Output, "older.pak"), "paired");
        File.WriteAllText(Path.Combine(Output, "music.PAK"), "standalone");
        File.WriteAllText(Path.Combine(Output, "other.zip"), "ignored");
        var work = Directory.CreateDirectory(Path.Combine(Projects, ".work.tmp"));
        File.WriteAllText(Path.Combine(work.FullName, "staged.reprise"), "ignored");
        File.SetLastWriteTimeUtc(Path.Combine(Output, "older.reprise"), DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(Path.Combine(Output, "music.PAK"), DateTime.UtcNow.AddDays(-1));
        await model.RefreshProjectsAsync();
        Assert.Equal(Output, model.ProjectFolder);
        Assert.Equal(5, model.Projects.Count);
        Assert.Equal(["music.PAK", "older.reprise"], model.Projects.TakeLast(2).Select(p => Path.GetFileName(p.FilePath)));
        Assert.Equal(3, model.Projects.Count(p => p.Kind == "Unreal Archive" && p.ActionLabel == "Import"));
        Assert.Equal(2, model.Projects.Count(p => p.Kind == "Reprise Project" && p.ActionLabel == "Open"));
        Assert.Equal("2 KB", model.Projects.Single(p => p.Name == "draft" && p.IsArchive).Size);
        Assert.All(model.Projects, p => Assert.Equal(new FileInfo(p.FilePath).Length, p.Bytes));
        Assert.Throws<OperationCanceledException>(() => ProjectFile.Discover(Output, new(true)));
    }

    [Fact]
    public async Task ImportingArchiveStartsAnUnsavedProjectWithoutASaveTarget()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Mix.reprise", _ => Task.FromResult(true), true, default));
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2), "Mix.pak", _ => Task.FromResult(true), true, default));
        Assert.Equal("Untitled project", model.ProjectTitle);
        Assert.True(model.HasUnsavedChanges);
        Assert.Null(model.SaveTarget);
    }

    private async Task<OpenedMod> PrepareAsync(uint id)
    {
        string hash = await ModProject.HashAsync(Bank, default);
        string file = Path.Combine(root.FullName, $"{Guid.NewGuid():N}.reprise");
        SongEdit edit = new(id, null, Wave, 1, [new("Custom", 200, 900, RepeatMode.Continuous)], false, new(10, 5));
        await ModProject.WriteAsync(file, hash, "", [edit], default);
        return await OpenedMod.OpenAsync(new(Bank, root.FullName, "", "", ""), file, tracks, default, hash);
    }

    [Fact]
    public async Task SwitchReplacesUnrelatedSongsOnlyAfterConfirmationAndReleasesOldSources()
    {
        Assert.Null(model.SaveTarget);
        Task<bool> Unexpected(string _) => throw new InvalidOperationException("Unexpected prompt");
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "A.reprise", Unexpected, true, default));
        string? first = model.ActivePath;
        Assert.True(model.HasAudio);
        Assert.Equal(200, model.Region.Start);
        Assert.Equal(10, model.FadeInMs);
        Assert.False(model.HasUnsavedChanges);
        model.FadeOutMs = 20;
        Assert.True(model.HasUnsavedChanges);
        var rejected = await PrepareAsync(2);
        string rejectedPath = rejected.Songs[0].AudioPath;
        Assert.False(await model.ApplyModAsync(rejected, "B.reprise", titles =>
        {
            Assert.Contains("One", titles);
            return Task.FromResult(false);
        }, true, default));
        Assert.False(File.Exists(rejectedPath));
        Assert.True(File.Exists(first));
        Assert.Equal("A", model.ProjectTitle);
        Assert.Equal("A.reprise", model.SaveTarget);
        Assert.Equal(20, model.FadeOutMs);
        Assert.False(await model.ImportModAsync("missing.reprise", Unexpected, true));
        Assert.Equal(first, model.ActivePath);
        Assert.True(model.HasUnsavedChanges);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2), "B.reprise", _ => Task.FromResult(true), true, default));
        Assert.False(File.Exists(first));
        Assert.Equal("B", model.ProjectTitle);
        Assert.Equal("B.reprise", model.SaveTarget);
        Assert.Equal(2u, Assert.Single(model.ExportItems()).Edit.Id);
        Assert.False(model.HasUnsavedChanges);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "A.reprise", Unexpected, true, default));
        Assert.Equal(1u, Assert.Single(model.ExportItems()).Edit.Id);
    }

    [Fact]
    public async Task DraftCannotSilentlyOmitEditsMissingAfterRescan()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AddRegion();
        await model.SelectTrackAsync(tracks[1]);
        model.FadeInMs = 40;
        model.SetLibrary(model.Game!, [tracks[1]], []);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => model.SaveProjectAsync("partial"));
        Assert.Contains("missing", ex.Message);
        Assert.True(model.HasUnsavedChanges);
        Assert.False(Directory.Exists(Projects));
        model.SetLibrary(model.Game!, tracks, []);
        Assert.Equal(2, model.ExportItems().Count);
    }

    [Fact]
    public async Task CancellingBeforeSwitchKeepsLoadedProjectAndDisposesNewSources()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "A.reprise", _ => Task.FromResult(true), true, default));
        var second = await PrepareAsync(2);
        var source = second.Songs[0].AudioPath;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            model.ApplyModAsync(second, "B.reprise", _ => Task.FromResult(true), true, new(true)));
        Assert.False(File.Exists(source));
        Assert.Equal("A", model.ProjectTitle);
        Assert.True(File.Exists(model.ActivePath));
        Assert.Equal(1u, Assert.Single(model.ExportItems()).Edit.Id);
        model.SelectRegion(0);
        Assert.True(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task MergePreservesUnrelatedEditsAndNewProjectCanBeCancelled()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AddRegion();
        Assert.True(model.HasUnsavedChanges);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2), "merge.reprise",
            _ => throw new InvalidOperationException("No conflict"), false, default));
        Assert.Equal(2, model.ExportItems().Count);
        Assert.False(await model.NewProjectAsync(() => Task.FromResult(false)));
        Assert.Equal(2, model.ExportItems().Count);
        Assert.True(await model.NewProjectAsync(() => Task.FromResult(true)));
        Assert.Empty(model.ExportItems());
        Assert.False(model.HasUnsavedChanges);
        Assert.False(model.HasReplacement);
        Assert.Equal(Wave, model.ActivePath);
    }
}

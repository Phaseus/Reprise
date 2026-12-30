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
    public async Task UndoRedoRespectsSaveBaselineAndGroupsOneDrag()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Saved.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.False(model.CanUndo);
        var original = model.Region;
        model.SetHandleDrag(true);
        model.MovePoint(true, 205);
        model.MovePoint(true, 230);
        model.MovePoint(true, 360);
        model.SetHandleDrag(false);
        Assert.True(model.HasUnsavedChanges);
        await model.UndoAsync();
        Assert.Equal(original, model.Region);
        Assert.False(model.CanUndo);
        Assert.False(model.HasUnsavedChanges);
        await model.RedoAsync();
        Assert.Equal(360, model.Region.Start);
        await model.UndoAsync();
        model.FadeInMs = 50;
        Assert.False(model.CanRedo);
        await model.UndoAsync();
        Assert.Equal(10, model.FadeInMs);
        Assert.False(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task HistoryIsIsolatedAcrossSongsAndProjects()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AddRegion();
        model.AssistantOpen = true;
        model.CrossfadeMs = 4;
        model.AcceptSuggestion();
        await model.SelectTrackAsync(tracks[1]);
        Assert.False(model.CanUndo);
        model.FadeOutMs = 50;
        await model.SelectTrackAsync(tracks[0]);
        await model.UndoAsync();
        Assert.Equal(0, model.Region.CrossfadeMs);
        Assert.True(model.IsCustom);
        await model.UndoAsync();
        Assert.False(model.IsCustom);
        await model.RedoAsync();
        await model.RedoAsync();
        Assert.Equal(4, model.Region.CrossfadeMs);
        await model.SelectTrackAsync(tracks[1]);
        await model.UndoAsync();
        Assert.Equal(0, model.FadeOutMs);
        Assert.True(await model.NewProjectAsync(() => Task.FromResult(true)));
        Assert.False(model.CanRedo);
        await model.SelectTrackAsync(tracks[0]);
        Assert.False(model.CanUndo);
    }

    [Fact]
    public async Task UndoRefusesChangedAudioReimportedFromSamePath()
    {
        await model.SelectTrackAsync(tracks[0]);
        var source = Path.Combine(root.FullName, "change.wav");
        File.Copy(Wave, source);
        await model.ImportAsync(source);
        model.AddRegion();
        var loop = model.Region;
        using (var file = File.Create(source))
        {
            ConversionPcm.WriteHeader(file, 1, 48000, 4800);
            file.Write(new byte[4800]);
        }
        await model.ImportAsync(source);
        await model.UndoAsync();
        Assert.Contains("duration or sample rate changed", model.Status);
        Assert.False(model.IsCustom);
        Assert.False(model.CanRedo);
        File.Copy(Wave, source, true);
        await model.UndoAsync();
        Assert.Equal(loop, model.Region);
    }

    [Fact]
    public async Task RestoringAudioKeepsTitlesAndLoopsAndRejectsMissingSources()
    {
        await model.SelectTrackAsync(tracks[0]);
        var path = Path.Combine(root.FullName, "Artist - Title.wav");
        File.Copy(Wave, path);
        await model.ImportAsync(path);
        Assert.Equal("Artist - Title", model.TrackTitle);
        model.TrackTitle = "AC/DC — Edited";
        model.AddRegion();
        var loop = model.Region;
        await model.ImportAsync(Wave);
        File.Delete(path);
        await model.UndoAsync();
        Assert.Equal(Wave, model.ActivePath);
        Assert.False(model.CanRedo);
        Assert.Contains("Could not restore", model.Status);
        File.Copy(Wave, path);
        await model.UndoAsync();
        Assert.Equal(path, model.ActivePath);
        Assert.Equal(loop, model.Region);
        var entry = Assert.Single(model.ExportItems()).Entry;
        Assert.Equal("AC/DC — Edited", entry.Replacement);
        Assert.Equal("One", entry.Original);
        Assert.DoesNotContain(root.FullName, Tracklist.Format([entry], TracklistFormat.Plain, false));
        await model.RedoAsync();
        Assert.Equal("song", model.TrackTitle);
        Assert.False(model.IsCustom);
        await model.RevertAsync();
        Assert.False(model.HasReplacement);
        await model.UndoAsync();
        Assert.Equal("song", model.TrackTitle);
        Assert.True(model.Replacement);
    }

    [Fact]
    public async Task HistoryRestoresMatchingWithoutNewAnalysisAndUnknownTitlesStayPrivate()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1, new(-18, -12, -1)), "Saved.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.Equal("Unknown replacement", Assert.Single(model.ExportItems()).Entry.Replacement);
        await model.ToggleVolumeMatchAsync();
        Assert.False(model.VolumeMatched);
        await model.UndoAsync();
        Assert.True(model.VolumeMatched);
        Assert.False(model.HasUnsavedChanges);
        model.TrackTitle = "First";
        model.TrackTitle = "First track";
        await model.UndoAsync();
        Assert.Equal("", model.TrackTitle);
        Assert.False(model.HasUnsavedChanges);
        await model.RedoAsync();
        Assert.Equal("First track", model.TrackTitle);
    }

    [Fact]
    public async Task LoopAssistantKeepsProposalsOutOfSavesAndExportsUntilAccepted()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        var original = model.Region;
        model.AssistantOpen = true;
        model.CrossfadeMs = 5;
        Assert.True(model.HasSuggestion);
        Assert.False(model.HasUnsavedChanges);
        Assert.Equal(original, Assert.Single(model.ExportItems()).Edit.Selected);
        Assert.Equal(5, model.AuditionRegion.CrossfadeMs);
        model.RevertSuggestion();
        Assert.False(model.HasSuggestion);
        Assert.Equal(original, model.AuditionRegion);
        model.CrossfadeMs = 5;
        model.AcceptSuggestion();
        Assert.True(model.HasUnsavedChanges);
        Assert.False(model.HasSuggestion);
        Assert.Equal(1, model.RegionIndex);
        Assert.Equal(5, Assert.Single(model.ExportItems()).Edit.Selected!.CrossfadeMs);
        model.CrossfadeMs = 0;
        model.AcceptSuggestion();
        Assert.False(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task SuggestionsCombineAndApplyToAPresetAsOneNewLoop()
    {
        // Deliberately different first and last samples, each near a zero.
        using (var file = File.OpenWrite(Wave))
        using (var writer = new BinaryWriter(file))
        {
            file.Position = 44;
            for (int i = 0; i < 4800; i++)
                writer.Write((short)(i is 20 or 4780 ? 0 : i < 2400 ? 12000 : -12000));
        }
        await model.SelectTrackAsync(tracks[0]);
        var preset = model.Region;
        model.AssistantOpen = true;
        Assert.True(model.HighRisk);
        await model.SuggestLoopAsync(LoopAction.SnapStart);
        await model.SuggestLoopAsync(LoopAction.SnapEnd);
        Assert.Equal((20,4781), (model.AuditionRegion.Start, model.AuditionRegion.End));
        Assert.True(model.CanAudition);
        Assert.Equal(preset, model.Region);
        Assert.False(model.HasUnsavedChanges);
        model.CrossfadeMs = 5;
        model.AcceptSuggestion();
        Assert.Equal(RepeatMode.Continuous, model.Region.Mode);
        Assert.Equal(1, model.RegionIndex);
        Assert.True(model.HasUnsavedChanges);
        model.MovePoint(true, 400);
        Assert.Equal(5, model.Region.CrossfadeMs);
        model.SelectRegion(0);
        Assert.Equal(preset, model.Region);
        Assert.Equal(0, model.CrossfadeMs);
        model.SelectRegion(1);
        Assert.Equal(5, model.CrossfadeMs);
    }

    [Fact]
    public async Task StaleSuggestionsNeverFollowAnEditOrAChangeOfSource()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AssistantOpen = true;
        model.CrossfadeMs = 15;
        model.AssistantOpen = false;
        Assert.False(model.HasSuggestion);
        Assert.False(model.HasUnsavedChanges);
        model.AssistantOpen = true;
        model.CrossfadeMs = 20;
        await model.SelectTrackAsync(tracks[1]);
        Assert.False(model.HasSuggestion);
        Assert.False(model.HasPendingProjects);
        model.CrossfadeMs = 35;
        model.MovePoint(true, 500);
        Assert.False(model.HasSuggestion);
        Assert.Equal(0, model.Region.CrossfadeMs);
        model.SearchRangeMs = null;
        await model.SuggestLoopAsync(LoopAction.Improve);
        Assert.Contains("range", model.Status);
        Assert.False(model.HasSuggestion);
    }

    [Fact]
    public async Task ZoomPanAndSeekLeaveEditsAloneAndResetOnTrackChange()
    {
        await model.SelectTrackAsync(tracks[0]);
        var region = model.Region;
        var full = model.View;
        model.Zoom(1, .5);
        Assert.True(model.IsZoomed);
        Assert.Equal(.5, model.PanPosition);
        model.PanPosition = 1;
        Assert.Equal(full.End, model.View.End);
        Assert.Equal(0, model.Frame);
        model.Seek(200);
        Assert.True(model.View.Contains(200));
        Assert.False(model.HasPendingProjects);
        Assert.Equal(region, model.Region);
        await model.SelectTrackAsync(tracks[1]);
        Assert.Equal(full, model.View);
        Assert.False(model.IsZoomed);
    }

    [Fact]
    public async Task ClosingWaitsForPendingAudioAndPreservesTheDraft()
    {
        await model.SelectTrackAsync(tracks[0]);
        model.AddRegion();
        var load = model.SelectTrackAsync(tracks[1]);
        await model.StopLoadingAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await load;
        Assert.False(model.IsWorking);
        Assert.True(model.HasPendingProjects);
        Assert.False(await model.ReviewProjectsAsync(project =>
        {
            Assert.Equal(["One"], project.ChangedTracks);
            return Task.FromResult(CloseChoice.Cancel);
        }, _ => throw new InvalidOperationException("Unexpected save")));
    }

    [Fact]
    public async Task CannotSilentlyOverwriteASecondGamesOpenProject()
    {
        var first = model.Game!;
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Same.reprise",
            _ => Task.FromResult(true), true, default));
        model.SetLibrary(first with { Name = "Other" }, tracks, []);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2), "Same.reprise",
            _ => Task.FromResult(true), true, default));
        model.FadeInMs = 30;
        var conflict = await Assert.ThrowsAsync<InvalidDataException>(() => model.SaveProjectAsync("Same", model.SaveTarget));
        Assert.Contains("another game", conflict.Message);
        Assert.True(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task ClosingReviewsAllGamesAndDefersDiscardsUntilExit()
    {
        var first = model.Game!;
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        model.FadeOutMs = 40;
        model.SetLibrary(first with { Name = "Another game" }, tracks, []);
        await model.SelectTrackAsync(tracks[1]);
        Assert.False(model.HasUnsavedChanges);
        Assert.True(model.HasPendingProjects);
        model.AddRegion();
        model.Query = "hidden";
        var prompts = new List<PendingProject>();
        Assert.False(await model.ReviewProjectsAsync(project =>
        {
            prompts.Add(project);
            return Task.FromResult(prompts.Count == 1 ? CloseChoice.Discard : CloseChoice.Cancel);
        }, _ => throw new InvalidOperationException("Unexpected save")));
        Assert.Equal(["Another game", "Game"], prompts.Select(p => p.Game.Name));
        Assert.Null(prompts[0].Target);
        Assert.Equal(["Two"], prompts[0].ChangedTracks);
        Assert.Equal("Mix.reprise", prompts[1].Target);
        Assert.Equal(["One"], prompts[1].ChangedTracks);
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal(1, model.RegionIndex);
        Assert.Equal("Another game", model.Game!.Name);
        Assert.True(await model.ReviewProjectsAsync(_ => Task.FromResult(CloseChoice.Discard),
            _ => throw new InvalidOperationException("Unexpected save")));
        Assert.True(model.HasPendingProjects);
    }

    [Fact]
    public async Task FailedOrCancelledSaveStopsClosingWithoutChangingGames()
    {
        var first = model.Game!;
        await model.SelectTrackAsync(tracks[0]);
        model.FadeInMs = 10;
        model.SetLibrary(first with { Name = "Other" }, [tracks[1]], []);
        await model.SelectTrackAsync(tracks[1]);
        int attempts = 0;
        Assert.False(await model.ReviewProjectsAsync(_ => Task.FromResult(CloseChoice.Save), async project =>
        {
            attempts++;
            Assert.Equal(first, project.Game);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                model.SaveProjectAsync(project.Game, "Draft", null));
            Assert.Contains("supported original", error.Message);
            return false;
        }));
        Assert.Equal(1, attempts);
        Assert.Equal("Other", model.Game!.Name);
        Assert.Equal(tracks[1], model.Selected);
        Assert.True(model.HasPendingProjects);
        Assert.False(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task CleanProjectSkipsReviewAndEmptyRevertCannotOverwriteSavedProject()
    {
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        Task<bool> Unexpected(PendingProject _) => throw new InvalidOperationException("Unexpected save");
        Assert.True(await model.ReviewProjectsAsync(_ => throw new InvalidOperationException("Clean"), Unexpected));
        await model.RevertAsync();
        Assert.False(await model.ReviewProjectsAsync(project =>
        {
            Assert.Contains("empty projects", project.SaveIssue);
            Assert.Equal(["One"], project.ChangedTracks);
            return Task.FromResult(CloseChoice.Save);
        }, Unexpected));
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
    public async Task ShowsReleaseLabelsWithoutOpeningProjectsOrHidingUnsupportedFiles()
    {
        Directory.CreateDirectory(Projects);
        var details = new ModMetadata(ModVersion: "v1.10.0");
        await ModProject.WriteAsync(Path.Combine(Projects, "mix.reprise"), "bank", "",
            [new(2, null, Wave, 0, [], false, default)], default, details);
        await using (var stream = File.Create(Path.Combine(Output, "mix.pak")))
        {
            using var payload = new MemoryStream([1, 2, 3]);
            await PakV3.WriteAsync(stream, OmegaStrikersPackage.Mount, [new("Media/2.wem", payload)], default, details);
        }
        File.WriteAllText(Path.Combine(Output, "unsupported.pak"), "bad");
        await model.RefreshProjectsAsync();
        Assert.Equal(3, model.Projects.Count);
        Assert.Equal(2, model.Projects.Count(p => p.Description.Contains("Version v1.10.0")));
        Assert.Null(model.Projects.Single(p => p.Name == "unsupported").ModVersion);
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

    [Fact]
    public async Task VolumeMatchIsPartOfTheSavedReplacementAndClearsOnNewImport()
    {
        var match = new VolumeMatch(-15, -21, -3);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1, match), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.True(model.VolumeMatched);
        Assert.True(model.ShowVolumeMatch);
        Assert.Contains("limited", model.VolumeDescription);
        Assert.Equal(match, Assert.Single(model.ExportItems()).Edit.VolumeMatch);
        Assert.False(model.HasUnsavedChanges);
        await model.LoadAsync(false);
        Assert.False(model.ShowVolumeMatch);
        Assert.False(model.HasUnsavedChanges);
        await model.LoadAsync(true);
        await model.ToggleVolumeMatchAsync();
        Assert.False(model.VolumeMatched);
        Assert.True(model.HasUnsavedChanges);
        Assert.Null(Assert.Single(model.ExportItems()).Edit.VolumeMatch);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1, match), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        await model.ImportAsync(Wave);
        Assert.False(model.VolumeMatched);
        await model.ToggleVolumeMatchAsync();
        Assert.Contains("FFmpeg", model.Status);
        Assert.False(model.VolumeMatched);
    }

    [Fact]
    public async Task CannotGuessAMissingReferenceForVolumeMatching()
    {
        var missing = tracks[0] with { AudioPath = null };
        model.SetLibrary(model.Game!, [missing], []);
        await model.SelectTrackAsync(missing);
        await model.ImportAsync(Wave);
        await model.ToggleVolumeMatchAsync();
        Assert.Contains("Missing original", model.Status);
        Assert.True(model.HasAudio);
        Assert.False(model.VolumeMatched);
    }

    [Fact]
    public async Task DetailsAreProjectScopedAndIncludedInUnsavedPrompts()
    {
        var details = new ModMetadata("Mix", "Artist");
        Assert.True(await model.ApplyModAsync(await PrepareAsync(1, metadata: details), "Mix.reprise",
            _ => Task.FromResult(true), true, default));
        Assert.Equal(details, model.Metadata);
        Assert.False(model.HasPendingProjects);
        model.SetMetadata(details with { ModVersion = "2.0" });
        Assert.True(model.HasUnsavedChanges);
        model.SetMetadata(null);
        Assert.True(model.HasUnsavedChanges);
        Assert.False(await model.ReviewProjectsAsync(p =>
        {
            Assert.Equal(["Mod details"], p.ChangedTracks);
            return Task.FromResult(CloseChoice.Cancel);
        }, _ => throw new InvalidOperationException()));
        model.SetMetadata(details);
        Assert.False(model.HasUnsavedChanges);
        Assert.True(await model.ApplyModAsync(await PrepareAsync(2, metadata: new("Other")), "Other.reprise",
            _ => Task.FromResult(true), false, default));
        Assert.Equal(details, model.Metadata);
        Assert.True(await model.NewProjectAsync(() => Task.FromResult(true)));
        Assert.Null(model.Metadata);
        Assert.False(model.HasPendingProjects);
    }

    private async Task<OpenedMod> PrepareAsync(uint id, VolumeMatch? match = null, ModMetadata? metadata = null)
    {
        string hash = await ModProject.HashAsync(Bank, default);
        string file = Path.Combine(root.FullName, $"{Guid.NewGuid():N}.reprise");
        SongEdit edit = new(id, null, Wave, 1, [new("Custom", 200, 900, RepeatMode.Continuous)], false, new(10, 5))
            { VolumeMatch = match };
        await ModProject.WriteAsync(file, hash, "", [edit], default, metadata);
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

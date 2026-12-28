using Reprise.Core;

namespace Reprise.Desktop;

public sealed record ProjectFile(string FilePath, DateTime Modified, long Bytes)
{
    public string Name => Path.GetFileNameWithoutExtension(FilePath);
    public bool IsArchive => FilePath.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
    public string Kind => IsArchive ? "Unreal Archive" : "Reprise Project";
    public string ActionLabel => IsArchive ? "Import" : "Open";
    public string ActionName => IsArchive ? $"Import {Name} into a new project" : $"Open project {Name}";
    public string LastSaved => Modified.ToLocalTime().ToString("dd MMM yyyy   HH:mm");
    public string Size => Bytes < 1024 * 1024 ? $"{Bytes / 1024d:0.#} KB" : $"{Bytes / 1048576d:0.#} MB";

    internal static ProjectFile[] Discover(string output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var files = new List<ProjectFile>();
        void Scan(string path)
        {
            var folder = new DirectoryInfo(path);
            if (!folder.Exists) return;
            foreach (var file in folder.EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (file.Extension.Equals(".reprise", StringComparison.OrdinalIgnoreCase) ||
                    file.Extension.Equals(".pak", StringComparison.OrdinalIgnoreCase))
                    files.Add(new(file.FullName, file.LastWriteTimeUtc, file.Length));
            }
        }
        Scan(GameFolders.Projects(output));
        Scan(output);
        return files.OrderByDescending(f => f.Modified).ThenBy(f => f.Name).ToArray();
    }
}

public sealed partial class Workspace
{
    private readonly Dictionary<string, string> activeProjects = [];
    private sealed record SavedLoops(int Selection, LoopRegion[] Regions)
    {
        public SavedLoops(LoopList loops) : this(loops.Selection, loops.ToArray()) { }
        public bool Matches(LoopList loops) => Selection == loops.Selection && Regions.SequenceEqual(loops);
    }

    // Keep editor values only. Decoded audio, playback position and preview mode are transient.
    private sealed record SavedSong(string? Replacement, bool Full, bool ThemeOnly, AudioFades Fades,
        SavedLoops Original, SavedLoops Set, SavedLoops Imported)
    {
        public SavedSong(Song song) : this(song.Replacement, song.Full, song.ThemeOnly, song.Fades,
            new(song.OriginalLoops), new(song.SetLoops), new(song.ReplacementLoops)) { }

        public bool Matches(Song song) => Replacement == song.Replacement && Full == song.Full &&
            ThemeOnly == song.ThemeOnly && Fades == song.Fades && Original.Matches(song.OriginalLoops) &&
            Set.Matches(song.SetLoops) && Imported.Matches(song.ReplacementLoops);
    }
    public IReadOnlyList<ProjectFile> Projects { get; private set; } = [];
    public string ProjectFolder { get; private set; } = "";
    public string ProjectMessage { get; private set; } = "Select a game to see its projects and archives.";
    public bool HasGame => Game != null;
    internal string? SaveTarget => Game != null && activeProjects.GetValueOrDefault(Game.Name) is { } path &&
        path.EndsWith(".reprise", StringComparison.OrdinalIgnoreCase) ? path : null;
    public bool HasUnsavedChanges => Game is { } game && songs.Any(pair => pair.Key.Game == game.Name &&
        (pair.Value.Saved is { } saved ? !saved.Matches(pair.Value) : pair.Value.Modified));
    public string ProjectTitle => Game == null ? "No game selected" :
        Path.GetFileNameWithoutExtension(activeProjects.GetValueOrDefault(Game.Name)) ?? "Untitled project";
    private static readonly string AppVersion = typeof(Workspace).Assembly.GetName().Version!.ToString(3);
    public string WindowTitle => $"Reprise v{AppVersion} - {ProjectTitle}";
    public string ProjectState => HasUnsavedChanges ? "Unsaved changes" :
        Game != null && activeProjects.ContainsKey(Game.Name) ? "Saved" : "No edits";

    private void MarkEdited()
    {
        if (ModifiedOnly && track != null && Current.Modified != Filtered.Contains(track))
            Filter();
        if (track != null && Game != null)
            Changed(nameof(HasUnsavedChanges), nameof(ProjectState));
    }

    internal async Task<string[]> ProjectFilesAsync(ProjectFile project, CancellationToken token)
    {
        var library = tracks;
        return await Task.Run(async () =>
        {
            var names = project.IsArchive
                ? OmegaStrikersPackage.ListFiles(project.FilePath)
                : (await ModProject.ListMediaAsync(project.FilePath, token)).Select(id => $"{id}.wem").ToArray();
            var titles = library.ToLookup(t => t.Id, t => t.Title);
            return names.Select(name =>
            {
                if (!uint.TryParse(Path.GetFileNameWithoutExtension(name), out var id)) return name;
                var title = titles[id].FirstOrDefault();
                return title == null ? name : $"{name}   ·   {title}";
            }).ToArray();
        }, token);
    }

    private void MarkSaved(string path)
    {
        activeProjects[Game!.Name] = path;
        foreach (var (key, song) in songs)
            if (key.Game == Game.Name) song.Saved = song.Modified ? new(song) : null;
    }

    // A rescan can hide an edited track until its original bank or profile is restored.
    private bool HasUnavailableEdits()
    {
        var available = tracks.ToHashSet();
        return songs.Any(pair => pair.Key.Game == Game!.Name && pair.Value.Modified && !available.Contains(pair.Key.Track));
    }

    internal async Task RefreshProjectsAsync()
    {
        if (IsWorking) return;
        Projects = [];
        ProjectFolder = "";
        ProjectMessage = "Select a game to see its projects and archives.";
        if (Game == null) { Changed(); return; }
        ProjectMessage = "Looking for projects and archives…";
        var op = Begin(ProjectMessage);
        try
        {
            string directory = ExportDirectory;
            ProjectFolder = directory;
            var files = await Task.Run(() => ProjectFile.Discover(directory, op.Token), op.Token);
            if (loading != op) return;
            Projects = files;
            ProjectMessage = files.Length == 0 ? "No projects or archives yet. Edit a song and choose Save as, or open a file from another folder." : "";
            int archives = files.Count(file => file.IsArchive);
            Status = $"{Game.Name}   ·   Projects: {files.Length - archives}   ·   Archives: {archives}";
        }
        catch (OperationCanceledException) { if (loading == op) ProjectMessage = "Search cancelled. Choose Refresh to try again."; }
        catch (Exception ex) { if (loading == op) Status = ProjectMessage = ex.Message; }
        finally { Finish(op); }
    }

    internal async Task<bool> SaveProjectAsync(string name, string? replacePath = null)
    {
        if (!CanExport || Game == null) return false;
        if (HasUnavailableEdits())
            throw new InvalidDataException("Some edited tracks are missing. Restore the previous game folder and profile before saving.");
        var settings = ModSettingsFor(Game);
        string directory = ExportDirectory;
        var edits = ExportItems().Select(item => item.Edit).ToArray();
        foreach (var set in edits.Where(edit => edit.IntroId != null))
        {
            if (!edits.Any(edit => edit.Id == set.IntroId)) continue;
            var intro = tracks.First(t => t.Id == set.IntroId);
            var theme = tracks.First(t => t.Id == set.Id);
            throw new InvalidDataException($"“{intro.Title}” has its own edits and is also part of “{theme.SetName ?? theme.Title}”. " +
                $"To keep the set, select “{intro.Title}” in the library and choose Revert track. " +
                $"To keep the individual intro instead, select “{theme.Title}” and choose Revert set.");
        }
        foreach (var item in tracks)
        {
            var song = songs[(Game.Name, item)];
            if (!song.Modified) continue;
            if (!item.CanPackage || item.BankPath != settings.Bank)
                throw new InvalidDataException($"{item.Title} is outside the supported music bank. No project was saved.");
            if (HasExtraLoops(item, song))
                throw new InvalidDataException($"{item.Title} has separate original preview loops. Remove those loops before saving the active source.");
            if (song.Replacement == null && item.IntroId != null &&
                (song.SetLoops.Frames == 0 || !tracks.Any(t => t.Id == item.IntroId && t.BankPath == item.BankPath && t.AudioPath != null)))
                throw new InvalidDataException($"Open the set editor for {item.Title} before saving.");
        }
        using var op = new CancellationTokenSource();
        export = op;
        Status = "Saving and verifying source audio…";
        Changed();
        try
        {
            string path = await Task.Run(() => replacePath == null
                ? ModProject.SaveAsync(settings, edits, directory, name, op.Token)
                : ModProject.ReplaceAsync(settings, edits, replacePath, op.Token), op.Token);
            MarkSaved(path);
            Status = $"Saved project   ·   {path}";
            return true;
        }
        catch (OperationCanceledException) { Status = "Project save cancelled."; return false; }
        finally { export = null; Changed(); }
    }

    private static bool HasExtraLoops(LibraryTrack item, Song song) =>
        (song.Replacement != null || item.IntroId == null) && song.SetLoops.Count > 0 ||
        (song.Replacement != null || item.IntroId != null) && song.OriginalLoops.Count > 0;

    internal async Task<bool> NewProjectAsync(Func<Task<bool>> confirm)
    {
        if (Game == null || IsWorking || HasUnsavedChanges && !await confirm()) return false;
        var previous = ResetProject(Game.Name);
        ModifiedOnly = false;
        if (track != null) await SelectTrackAsync(track);
        else Changed();
        await ReleaseImportsAsync(previous);
        return true;
    }

    private OpenedMod[] ResetProject(string game)
    {
        ClearAudio();
        foreach (var key in songs.Keys.Where(key => key.Game == game).ToArray())
            songs.Remove(key);
        foreach (var item in tracks) songs[(game, item)] = new();
        activeProjects.Remove(game);
        Replacement = InSet = false;
        var previous = imports.Where(entry => entry.Game == game).Select(entry => entry.Mod).ToArray();
        imports.RemoveAll(entry => entry.Game == game);
        return previous;
    }

    private async Task ReleaseImportsAsync(OpenedMod[] previous)
    {
        foreach (var mod in previous)
        {
            try { await Task.Run(mod.Dispose); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status = $"Could not remove temporary project audio. {ex.Message}";
            }
        }
    }
}

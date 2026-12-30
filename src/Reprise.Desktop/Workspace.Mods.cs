using Reprise.Core;

namespace Reprise.Desktop;

internal sealed record ExportItem(SongEdit Edit, string Title, string Detail, string? Issue, string OriginalTitle)
{
    public TracklistEntry Entry => new(OriginalTitle, Edit.TrackTitle ?? "Unknown replacement", Edit.Id, Edit.IntroId);
}

public sealed partial class Workspace
{
    private readonly List<(string Game, OpenedMod Mod)> imports = [];

    private ModSettings ModSettingsFor(GameSettings game)
        => ModSettingsFor(game, tracks);

    private ModSettings ModSettingsFor(GameSettings game, IReadOnlyList<LibraryTrack> library)
    {
        var encoder = game.SelectedEncoder;
        return new(RequireBank(library), game.Assets, game.Ffmpeg, game.PathFor(encoder), game.Vgmstream, encoder)
            { Metadata = details.GetValueOrDefault(game.Name) };
    }

    internal IReadOnlyList<ExportItem> ExportItems() => Game == null ? [] : ExportItems(Game.Name, tracks);

    private IReadOnlyList<ExportItem> ExportItems(string game, IReadOnlyList<LibraryTrack> library)
    {
        var items = new List<ExportItem>();
        foreach (var item in library)
        {
            var song = songs[(game, item)];
            if (!song.Modified) continue;
            bool replacement = song.Replacement != null;
            var loops = replacement ? song.ReplacementLoops :
                item.IntroId != null ? song.SetLoops : song.OriginalLoops;
            string? opening = !replacement && item.IntroId != null
                ? library.FirstOrDefault(t => t.Id == item.IntroId && t.BankPath == item.BankPath)?.AudioPath : null;
            var edit = new SongEdit(item.Id, song.ThemeOnly ? null : item.IntroId, song.Replacement ?? item.AudioPath ?? "",
                loops.Selection, loops.ToArray(), song.Full, song.Fades)
                { OriginalIntroPath = opening, VolumeMatch = song.VolumeMatch,
                    TrackTitle = replacement ? song.TrackTitle : "Original audio" };
            var loop = edit.Selected;
            string? issue = !item.CanPackage ? "This track does not support mod export." :
                edit.IntroId != null && item.PairExportIssue != null ? item.PairExportIssue :
                !replacement && item.IntroId != null && (opening == null || loops.Frames == 0 ||
                    loops.Count == 0 && song.OriginalLoops.Count != 0) ? "Open the set editor and edit the intro and theme together." :
                loops.Frames == 0 ? "Load valid audio for this song." :
                !replacement && !song.Full && song.Fades == default && loop == null ? "Select a custom loop to change this song." :
                loop == null && edit.IntroId != null && item.IntroMs is double ms && loops.Frames <= Math.Round(ms * loops.Rate / 1000, MidpointRounding.AwayFromZero)
                    ? "Choose a custom loop or longer audio." :
                loop != null && edit.IntroId == null && !item.CanCreateIntro ? "Custom loops are preview only on this track." :
                loop != null && loop.Mode != RepeatMode.Continuous ? "Choose Continuous to export this loop." :
                loop?.End < 2 ? "Choose a longer loop." : null;
            string source = replacement ? "Replacement" : "Original";
            string timing = loop == null ? (song.ThemeOnly ? "Theme only" : edit.IntroId != null ? "Game loop" : "Full track") :
                $"Loop {loops.Selection}   ·   {loop.Start / (double)loops.Rate:0.000}–{loop.End / (double)loops.Rate:0.000} s";
            if (loop != null || edit.IntroId != null)
                timing += (loop == null ? song.Full : loop.ReturnFrame == 0) ? "   ·   Repeat from start" : "   ·   Repeat from A";
            if (loop is { CrossfadeMs: > 0, Mode: RepeatMode.Continuous } && loops.Rate > 0)
                timing += $"\nLoop crossfade   ·   {CrossfadeInfo(loop, loops.Rate)}";
            if (edit.IntroId != null && item.NormalizesPair)
                timing += "\nReplaces original clip timing and fades with your split and fade settings.";
            if (song.VolumeMatch is { } match) timing += $"\n{MatchDescription(match)}";
            string ids = edit.IntroId == null ? item.Label : $"WEM {item.IntroId} + {item.Id}";
            string original = edit.IntroId == null ? item.Title : item.SetName ?? item.Title;
            items.Add(new(edit, $"{original}   ·   {ids}   ·   {source}",
                $"{timing}   ·   Fade in/out {song.Fades.InMs}/{song.Fades.OutMs} ms", issue, original));
        }
        return items;
    }

    internal async Task<bool> ImportModAsync(string path, Func<string, Task<bool>> confirm, bool switchProject = false)
    {
        if (IsWorking) return false;
        if (Game is not { } game) { Status = "Select a game before opening a mod."; return false; }
        if (Playing) TogglePlay();
        using var op = new CancellationTokenSource();
        export = op;
        Status = "Checking mod and audio…";
        Changed();
        try
        {
            var settings = ModSettingsFor(game);
            var pending = await Task.Run(() => OpenedMod.OpenAsync(settings, path, tracks, op.Token), op.Token);
            return await ApplyModAsync(pending, path, confirm, switchProject, op.Token);
        }
        catch (OperationCanceledException) { Status = "Import cancelled."; }
        catch (Exception ex) { Status = ex.Message; }
        finally { export = null; Changed(); }
        return false;
    }

    // Takes ownership even if the user cancels. Resolve every song before replacing any current edits.
    internal async Task<bool> ApplyModAsync(OpenedMod pending, string path, Func<string, Task<bool>> confirm,
        bool switchProject, CancellationToken token)
    {
        bool accepted = false;
        try
        {
            string game = Game!.Name;
            string bank = OriginalBank;
            var updates = new Dictionary<LibraryTrack, Song>();
            foreach (var edit in pending.Songs)
            {
                var target = tracks.Single(t => t.Id == edit.Id && t.BankPath == bank);
                var song = new Song
                {
                    Replacement = edit.AudioPath, TrackTitle = edit.TrackTitle, Full = edit.RepeatFull, Fades = edit.Fades, VolumeMatch = edit.VolumeMatch,
                    ThemeOnly = target.IntroId != null && edit.IntroId == null
                };
                song.ReplacementLoops.AddRange(edit.Loops);
                song.ReplacementLoops.Selection = edit.Selection;
                (song.ReplacementLoops.Rate, song.ReplacementLoops.Frames) = pending.Formats[edit.Id];
                updates.Add(target, song);
            }
            var affected = switchProject ? songs.Keys.Where(key => key.Game == game).Select(key => key.Track) : updates.Keys;
            var titles = affected.Where(t => songs[(game, t)].Modified).Select(t => t.Title).ToArray();
            if (switchProject && DetailsChanged(game)) titles = [.. titles, "Mod details"];
            bool needsConfirmation = switchProject ? HasUnsavedChanges : titles.Length > 0;
            if (needsConfirmation && !await confirm(string.Join(Environment.NewLine, titles)))
            {
                Status = "Kept current edits.";
                return false;
            }
            token.ThrowIfCancellationRequested();
            var clip = pending.TakeFirstPreview();
            var first = updates.Keys.First();
            OpenedMod[] previous = [];
            if (switchProject)
            {
                previous = ResetProject(game);
            }
            else
            {
                ClearAudio();
            }
            // Merging songs into an existing project must never silently replace its attribution.
            if (switchProject || !activeProjects.ContainsKey(game) && Metadata == null &&
                !songs.Any(p => p.Key.Game == game && p.Value.Modified))
                details[game] = pending.Metadata;
            imports.Add((game, pending));
            accepted = true;
            foreach (var (item, song) in updates)
            {
                song.Saved = songs[(game, item)].Saved;
                songs[(game, item)] = song;
            }
            if (switchProject && path.EndsWith(".reprise", StringComparison.OrdinalIgnoreCase))
                MarkSaved(game, path);
            track = first;
            Replacement = true;
            InSet = HasPair && !Current.ThemeOnly;
            SetAudio(clip);
            Query = "";
            if (!Filtered.Contains(first)) ClearCategories();
            Status = pending.Recovered ? $"Recovered {updates.Count} song(s) from encoded audio. Fades are baked in. Trimmed audio and alternate loops are unavailable." :
                $"Restored {updates.Count} song(s) with source audio, loops and fades.";
            await ReleaseImportsAsync(previous);
            return true;
        }
        finally
        {
            if (!accepted) pending.Dispose();
        }
    }
}

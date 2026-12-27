using Reprise.Core;

namespace Reprise.Desktop;

internal sealed record ExportItem(SongEdit Edit, string Title, string Detail, string? Issue);

public sealed partial class Workspace
{
    private readonly List<OpenedMod> imports = [];

    private ModSettings ModSettingsFor(GameSettings game)
    {
        var encoder = game.SelectedEncoder;
        return new(OriginalBank, game.Assets, game.Ffmpeg, game.PathFor(encoder), game.Vgmstream, encoder);
    }

    internal IReadOnlyList<ExportItem> ExportItems()
    {
        var items = new List<ExportItem>();
        foreach (var item in tracks)
        {
            var song = songs[(Game!.Name, item)];
            if (!song.Modified) continue;
            bool replacement = song.Replacement != null;
            var loops = replacement ? song.ReplacementLoops :
                item.IntroId != null ? song.SetLoops : song.OriginalLoops;
            string? opening = !replacement && item.IntroId != null
                ? tracks.FirstOrDefault(t => t.Id == item.IntroId && t.BankPath == item.BankPath)?.AudioPath : null;
            var edit = new SongEdit(item.Id, song.ThemeOnly ? null : item.IntroId, song.Replacement ?? item.AudioPath ?? "",
                loops.Selection, loops.ToArray(), song.Full, song.Fades) { OriginalIntroPath = opening };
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
            string ids = edit.IntroId == null ? item.Label : $"WEM {item.IntroId} + {item.Id}";
            items.Add(new(edit, $"{(edit.IntroId == null ? item.Title : item.SetName ?? item.Title)}   ·   {ids}   ·   {source}",
                $"{timing}   ·   Fade in/out {song.Fades.InMs}/{song.Fades.OutMs} ms", issue));
        }
        return items;
    }

    internal async Task ImportModAsync(string path, Func<string, Task<bool>> confirm)
    {
        if (IsWorking) return;
        if (Game is not { } game) { Status = "Select a game before opening a mod."; return; }
        if (Playing) TogglePlay();
        using var op = new CancellationTokenSource();
        export = op;
        OpenedMod? pending = null;
        Status = "Checking mod and audio…";
        Changed();
        try
        {
            var settings = ModSettingsFor(game);
            pending = await Task.Run(() => OpenedMod.OpenAsync(settings, path, tracks, op.Token), op.Token);
            var updates = new Dictionary<LibraryTrack, Song>();
            foreach (var edit in pending.Songs)
            {
                var target = tracks.Single(t => t.Id == edit.Id && t.BankPath == settings.Bank);
                var song = new Song
                {
                    Replacement = edit.AudioPath, Full = edit.RepeatFull, Fades = edit.Fades,
                    ThemeOnly = target.IntroId != null && edit.IntroId == null
                };
                song.ReplacementLoops.AddRange(edit.Loops);
                song.ReplacementLoops.Selection = edit.Selection;
                (song.ReplacementLoops.Rate, song.ReplacementLoops.Frames) = pending.Formats[edit.Id];
                updates.Add(target, song);
            }
            var conflicts = updates.Keys.Where(t => songs[(game.Name, t)].Modified).Select(t => t.Title).ToArray();
            if (conflicts.Length > 0 && !await confirm(string.Join(Environment.NewLine, conflicts)))
            {
                Status = "Kept current edits.";
                return;
            }
            op.Token.ThrowIfCancellationRequested();
            bool recovered = pending.Recovered;
            imports.Add(pending);
            pending = null;
            ClearAudio();
            foreach (var (item, song) in updates) songs[(game.Name, item)] = song;
            Query = "";
            export = null;
            var first = updates.Keys.First();
            if (!Filtered.Contains(first))
                ClearCategories();
            await SelectTrackAsync(first);
            if (Selected == first && HasAudio)
                Status = recovered ? $"Recovered {updates.Count} song(s) from encoded audio. Fades are baked in. Trimmed audio and alternate loops are unavailable." :
                    $"Restored {updates.Count} song(s) with source audio, loops and fades.";
        }
        catch (OperationCanceledException) { Status = "Import cancelled."; }
        catch (Exception ex) { Status = ex.Message; }
        finally
        {
            if (export == op) export = null;
            Changed();
            pending?.Dispose();
        }
    }
}

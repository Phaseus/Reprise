using Reprise.Core;

namespace Reprise.Desktop;

public sealed partial class Workspace
{
    // Keep immutable edits and source references only. The saved baseline is independent of history.
    private sealed record HistoryStep(string Label, SavedSong State, bool Replacement, bool InSet);
    private const int HistoryLimit = 100;
    private bool draggingHandle;
    public bool CanUndo => !IsWorking && Current.Undo.Count > 0;
    public bool CanRedo => !IsWorking && Current.Redo.Count > 0;
    public string UndoHint => CanUndo ? $"Undo {Current.Undo[^1].Label} (Ctrl+Z)" : "Undo (Ctrl+Z)";
    public string RedoHint => CanRedo ? $"Redo {Current.Redo[^1].Label} (Ctrl+Y)" : "Redo (Ctrl+Y)";

    internal void SetHandleDrag(bool active)
    {
        draggingHandle = active;
        Current.Group = null;
    }

    private HistoryStep Capture(string label) => new(label, new(Current), Replacement, InSet);

    private void Remember(string label, string? group = null)
    {
        var song = Current;
        long now = Environment.TickCount64;
        // Treat a drag as one edit and coalesce rapid typing/spinner changes.
        if (group == null || group != song.Group || group != "drag" && now - song.LastChange > 700)
        {
            if (song.Undo.Count == HistoryLimit) song.Undo.RemoveAt(0);
            song.Undo.Add(Capture(label));
        }
        song.Redo.Clear();
        song.Group = group;
        song.LastChange = now;
    }

    public Task UndoAsync() => RestoreHistoryAsync(false);
    public Task RedoAsync() => RestoreHistoryAsync(true);

    private async Task RestoreHistoryAsync(bool redo)
    {
        if (redo ? !CanRedo : !CanUndo) return;
        var song = Current;
        var from = redo ? song.Redo : song.Undo;
        var to = redo ? song.Undo : song.Redo;
        var step = from[^1];
        var path = step.Replacement ? step.State.Replacement : track?.AudioPath;
        var loops = step.Replacement ? step.State.Imported : step.InSet ? step.State.Set : step.State.Original;
        bool ChangedFormat(PreviewAudio audio) => loops.Frames > 0 &&
            (audio.Frames != loops.Frames || audio.Rate != loops.Rate);
        var clip = Audio;
        bool reload = clip == null || Replacement != step.Replacement || InSet != step.InSet ||
            ActivePath != path || ChangedFormat(clip);
        if (reload && path != null)
        {
            var game = Game;
            var theme = step.InSet && !step.Replacement ? track : null;
            var intro = IntroFor(theme);
            var op = Begin("Restoring audio…");
            try
            {
                clip = await Task.Run(() => DecodeAsync(path, game, theme, intro, op.Token), op.Token);
                op.Token.ThrowIfCancellationRequested();
                if (op != loading || Current != song || from.LastOrDefault() != step) return;
                if (ChangedFormat(clip))
                    throw new InvalidDataException("The source duration or sample rate changed. Restore the original file first.");
            }
            catch (OperationCanceledException) when (op.IsCancellationRequested) { return; }
            catch (Exception ex) { if (loading == op) Status = $"Could not restore audio. {ex.Message}"; return; }
            finally { Finish(op); }
        }
        if (Playing) TogglePlay();
        to.Add(Capture(step.Label));
        from.RemoveAt(from.Count - 1);
        song.Group = null;
        suggestion = null;
        selectedRegion = 0;
        step.State.Restore(song);
        Replacement = step.Replacement;
        InSet = step.InSet;
        if (reload)
        {
            ClearAudio();
            if (path != null && clip != null) SetAudio(clip);
        }
        else
        {
            player!.Cursor.SetFades(song.Fades);
            player.Cursor.SetVolumeMatch(Replacement ? song.VolumeMatch : null);
            UpdatePreset();
        }
        MarkEdited();
        Status = $"{(redo ? "Redid" : "Undid")} {step.Label}.";
        Changed();
    }
}

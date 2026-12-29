using Reprise.Core;

namespace Reprise.Desktop;

public sealed partial class Workspace
{
    private bool assistantOpen;
    private LoopRegion? suggestion;

    // A pending suggestion belongs only to the waveform and boundary audition.
    // Normal playback, save and export continue to use the selected region.
    internal LoopRegion AuditionRegion => suggestion ?? Region;
    public bool HasSuggestion => suggestion != null;
    public bool AssistantOpen
    {
        get => assistantOpen;
        set
        {
            if (assistantOpen == value) return;
            assistantOpen = value;
            if (!value) RevertSuggestion();
            Changed(nameof(AssistantOpen));
        }
    }

    public decimal? SearchRangeMs { get; set; } = 20;
    public decimal? CrossfadeMs
    {
        get => AuditionRegion.CrossfadeMs;
        set
        {
            if (!AssistantOpen || Audio == null || IsWorking || value is not (>= 0 and <= LoopRegion.MaxCrossfadeMs)) return;
            int ms = (int)Math.Round(value.Value, MidpointRounding.AwayFromZero);
            if (ms != AuditionRegion.CrossfadeMs)
                StageSuggestion(AuditionRegion with { CrossfadeMs = ms });
        }
    }

    // These thresholds describe a local slope change relative to PCM full scale,
    // after preview effects. They are listening cues only.
    private string Risk(LoopRegion loop) => Audio == null ? "—" :
        LoopAssistant.PreviewDiscontinuity(Audio, loop, Current.Fades, Replacement ? Current.VolumeMatch : null)
            switch { < .01 => "Low", < .05 => "Medium", _ => "High" };
    public bool LowRisk => Risk(AuditionRegion) == "Low";
    public bool HighRisk => Risk(AuditionRegion) == "High";
    public string RiskLabel => HasSuggestion && Risk(Region) != Risk(AuditionRegion)
        ? $"{Risk(Region)} → {Risk(AuditionRegion)}" : Risk(AuditionRegion);

    public string AssistantDetail
    {
        get
        {
            if (Audio == null) return "";
            var loop = AuditionRegion;
            var parts = new List<string>();
            string Delta(int frames) => $"{frames * 1000d / Audio.Rate:+0.000;-0.000;0} ms";
            if (loop.Start != Region.Start) parts.Add($"A {Delta(loop.Start - Region.Start)}");
            if (loop.End != Region.End) parts.Add($"B {Delta(loop.End - Region.End)}");
            if (Region.Mode == RepeatMode.Off)
                parts.Add(HasSuggestion ? "Enables Continuous" : "Accepting a change enables Continuous");
            if (loop.CrossfadeMs > 0 && loop.Mode != RepeatMode.Off)
                parts.Add(CrossfadeInfo(loop, Audio.Rate));
            else if (loop.CrossfadeMs != Region.CrossfadeMs) parts.Add("Remove crossfade");
            if (parts.Count == 0)
                parts.Add(loop.ReturnFrame == 0 ? "B returns to the beginning. Improve keeps A fixed." :
                    "B returns to A. Try a change, then listen before accepting.");
            return string.Join("   ·   ", parts);
        }
    }

    private static string CrossfadeInfo(LoopRegion loop, int rate)
    {
        int frames = loop.CrossfadeFrames(rate);
        if (frames == 0) return "Loop too short to blend";
        string duration = frames < Math.Round(loop.CrossfadeMs * rate / 1000d, MidpointRounding.AwayFromZero)
            ? $"Limited to {frames * 1000d / rate:0.###} ms" : $"Blend {loop.CrossfadeMs} ms";
        return loop.ReturnFrame < frames ? $"{duration} with mirrored opening" : $"{duration} into A";
    }

    internal async Task SuggestLoopAsync(LoopAction action)
    {
        if (!AssistantOpen || IsWorking || Audio is not { } clip) return;
        if (SearchRangeMs is not (>= 1 and <= LoopAssistant.MaxRangeMs))
        {
            Status = "Choose a search range from 1 to 250 ms.";
            return;
        }
        int radius = (int)Math.Round(SearchRangeMs.Value, MidpointRounding.AwayFromZero);
        var baseline = AuditionRegion;
        var op = Begin("Checking nearby loop points…");
        try
        {
            var next = await Task.Run(() => LoopAssistant.Suggest(clip, baseline, action, radius, op.Token), op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (op != loading || !AssistantOpen || Audio != clip || !ReferenceEquals(baseline, AuditionRegion)) return;
            if (next == null) Status = "No zero crossing in range. Increase the range or move the handle first.";
            else if (next == baseline) Status = action == LoopAction.Improve
                ? "No smoother join found in range. Try a wider search or a short crossfade."
                : "This handle is already at the best nearby crossing.";
            else StageSuggestion(next);
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            if (loading == op) Status = "Loop search cancelled.";
        }
        catch (Exception ex) { if (loading == op) Status = $"Could not check loop points. {ex.Message}"; }
        finally { Finish(op); }
    }

    private void StageSuggestion(LoopRegion candidate)
    {
        var edit = candidate with { Mode = Region.Mode };
        if (edit == Region) { RevertSuggestion(); return; }
        suggestion = edit.Mode == RepeatMode.Off ? edit with { Mode = RepeatMode.Continuous } : edit;
        if (Auditioning) player!.Cursor.SetAudition(true, suggestion);
        Status = Auditioning ? "Listening to the suggestion. Accept to keep this edit." :
            "Preview only. Choose Hear suggestion to listen, then Accept to keep this edit.";
        NotifyAssistant();
        TimelineChanged?.Invoke();
    }

    public void AcceptSuggestion()
    {
        if (IsWorking || Audio == null || suggestion == null) return;
        ApplyLoop(suggestion with { Name = IsCustom ? Region.Name : "Custom" });
        Status = $"Applied loop changes   ·   {StartTime} – {EndTime}";
    }

    public void RevertSuggestion()
    {
        if (suggestion == null) return;
        suggestion = null;
        if (Auditioning)
        {
            player!.Pause();
            player.Cursor.SetAudition(false);
            Tick();
        }
        Status = "Kept the previous loop.";
        NotifyAssistant();
        TimelineChanged?.Invoke();
    }

    private void NotifyAssistant() => Changed(nameof(HasSuggestion), nameof(CrossfadeMs), nameof(RiskLabel),
        nameof(LowRisk), nameof(HighRisk), nameof(AssistantDetail), nameof(AuditionLabel), nameof(CanAudition));
}

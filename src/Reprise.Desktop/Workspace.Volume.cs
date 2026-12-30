using Reprise.Core;

namespace Reprise.Desktop;

public sealed partial class Workspace
{
    public bool ShowVolumeMatch => HasTrack && Replacement && HasAudio;
    public bool VolumeMatched => Current.VolumeMatch != null;
    public string VolumeAction => VolumeMatched ? "Remove match" : "Match original volume";
    public string VolumeDescription => Current.VolumeMatch is { } match ? MatchDescription(match) :
        "Adjust this replacement to the original song’s loudness.";

    private static string MatchDescription(VolumeMatch match) =>
        $"Gain {match.GainDb:+0.00;-0.00;0.00} dB   ·   Original {match.OriginalLufs:0.0} LUFS   ·   Before matching {match.ReplacementLufs:0.0} LUFS" +
        (match.Limited ? "   ·   Gain limited for headroom" : "");

    internal async Task ToggleVolumeMatchAsync()
    {
        if (IsWorking || !ShowVolumeMatch || track == null || Game == null || Audio == null) return;
        if (VolumeMatched)
        {
            if (Playing) TogglePlay();
            Remember("remove volume match");
            Current.VolumeMatch = null;
            player!.Cursor.SetVolumeMatch(null);
            MarkEdited();
            Status = "Removed volume matching from this song.";
            Changed(nameof(VolumeMatched), nameof(VolumeAction), nameof(VolumeDescription),
                nameof(RiskLabel), nameof(LowRisk), nameof(HighRisk));
            return;
        }
        if (track.AudioPath is not { } originalPath)
        {
            Status = track.Issue ?? $"Missing original {track.Id}.wem. Restore the audio and rescan before matching volume.";
            return;
        }
        var settings = Game;
        var replacement = Audio;
        var theme = HasPair && !Current.ThemeOnly ? track : null;
        var intro = IntroFor(theme);
        var op = Begin("Measuring original and replacement loudness…");
        try
        {
            var match = await Task.Run(async () =>
            {
                var original = await DecodeAsync(originalPath, settings, theme, intro, op.Token);
                return await VolumeMatch.MeasureAsync(original, replacement, settings.Ffmpeg, op.Token);
            }, op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (loading != op || Audio != replacement) return;
            if (Playing) TogglePlay();
            player!.Cursor.SetVolumeMatch(match);
            Remember("match volume");
            Current.VolumeMatch = match;
            MarkEdited();
            Status = MatchDescription(match);
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            if (loading == op) Status = "Volume matching cancelled. No volume change was applied.";
        }
        catch (Exception ex)
        {
            if (loading == op) Status = $"Could not match volume. {ex.Message}";
        }
        finally { Finish(op); }
    }
}

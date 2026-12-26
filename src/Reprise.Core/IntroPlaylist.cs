namespace Reprise.Core;

/// <summary>Experimental single-WEM return point for a one-leaf v145 playlist.</summary>
internal static class IntroPlaylist
{
    // Only infer the candidate return frame. The caller must still reproduce and
    // compare every byte of the candidate bank with the original plus verified edits.
    internal static long? Detect(BankReport original, BankReport copy, MusicRoute route, WemMetadata media)
    {
        if (!Supports(original, route.SourceId)) return null;
        var segment = copy.Music!.Nodes.Single(n => n.Id == route.SegmentId);
        var timing = segment.Timing!;
        var clip = copy.Clips.Single(c => c.TrackId == route.TrackId);
        if (timing.EntryCandidateMs is not double entry || entry < 0 || entry >= media.DurationMs ||
            timing.DurationMs != media.DurationMs || timing.ExitCandidateMs != media.DurationMs ||
            clip.SourceDurationMs != media.DurationMs || clip.PlayAtMs != 0 || clip.BeginTrimMs != 0 || clip.EndTrimMs != 0)
            return null;
        var rule = copy.Music.Nodes.Single(n => n.Id == route.Steps[1].ContainerId).Rules.Single();
        if (rule.PlayPreEntry != (entry == 0)) return null;
        long frame = (long)Math.Round(entry * media.SampleRateHz / 1000, MidpointRounding.AwayFromZero);
        return frame * 1000d / media.SampleRateHz == entry ? frame : null;
    }

    // Accept only the three observed envelope shapes on clip 0. Unknown automation
    // can still be inspected, but must not be rewritten as a gain envelope.
    internal static bool SupportedAutomation(IReadOnlyList<ClipAutomation> curves)
    {
        foreach (var curve in curves)
        {
            if (curve.ClipIndex != 0) return false;
            for (int i = 1; i < curve.Points.Count; i++)
                if (curve.Points[i].Seconds <= curve.Points[i - 1].Seconds) return false;
        }
        return curves switch
        {
            [] => true,
            [var fadeIn] when FadeIn(fadeIn) => true,
            [var fadeIn, { Type: 4, Points: [
                { Seconds: 0, Value: 1, Interpolation: 9 },
                { Value: 1, Interpolation: 1 or 7 },
                { Value: 0, Interpolation: 9 }] }] => FadeIn(fadeIn),
            [{ Type: 0, Points: [
                { Seconds: >= -0.00001f and <= 0, Value: 0, Interpolation: 9 },
                { Seconds: > 0, Value: 0, Interpolation: 4 },
                { Value: >= -1 and < 0, Interpolation: 4 },
                { Value: >= -1 and < 0, Interpolation: 4 }] }] => true,
            _ => false
        };

        static bool FadeIn(ClipAutomation curve) => curve is { Type: 3, Points: [
            { Seconds: 0, Value: 0, Interpolation: 1 or 4 }, { Value: 1, Interpolation: 9 }] };
    }

    internal static bool Supports(BankReport bank, uint id)
    {
        if (bank.HasErrors || bank.Version != 145 || bank.Music is not { } music ||
            music.Routes.Where(r => r.SourceId == id).ToArray() is not [{ Steps: [_, var step] } route] ||
            bank.Sources.Where(s => s.SourceId == id).ToArray() is not [{ PluginId: 0x40001, StreamType: 0 or 2 }] ||
            bank.Clips.Where(c => c.TrackId == route.TrackId).ToArray() is not [{ EventId: 0, SourceDurationMs: > 0 }] ||
            music.Tracks.Where(t => t.Id == route.TrackId).ToArray() is not [var track] ||
            !SupportedAutomation(track.Automations) ||
            track.ParentId != route.SegmentId)
            return false;
        var segment = music.Nodes.SingleOrDefault(n => n.Id == route.SegmentId);
        var playlist = music.Nodes.SingleOrDefault(n => n.Id == step.ContainerId);
        return segment is { Children: [var child], Timing.Markers.Count: 2 } && child == route.TrackId &&
            segment.ParentId == step.ContainerId && playlist is { Children: [var only],
                Playlist: [{ SegmentId: 0, ChildCount: 1, Mode: 0, Loop: 1 },
                    { Mode: -1, ChildCount: 0, Loop: 0 } leaf] } &&
            playlist.Rules is [{ SyncType: 7, EntryType: 0, PlayPreEntry: true, MatchCueName: false,
                SourceIds: [uint.MaxValue], DestinationIds: [uint.MaxValue], JumpToId: 0, JumpType: 0,
                SourceCueFilter: 0, DestinationCueFilter: 0, FadeIn: { DurationMs: 0, OffsetMs: 0 },
                FadeOut: { DurationMs: 0, OffsetMs: 0 } }] &&
            playlist.Playlist.All(i => !i.Shuffle && i.LoopMin == 0 && i.LoopMax == 0) &&
            only == segment.Id && leaf.SegmentId == only && leaf.ItemId == step.PlaylistItemId &&
            music.Routes.Count(r => r.SegmentId == only || r.TrackId == track.Id) == 1;
    }
}

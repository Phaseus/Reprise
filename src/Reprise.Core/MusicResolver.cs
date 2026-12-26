namespace Reprise.Core;

/// <summary>Resolve pointers within one bank after all HIRC objects have been scanned.</summary>
internal sealed class MusicResolver(BankReport report, MusicHierarchy music,
    Action<Diagnostic> diagnose, CancellationToken token)
{
    private const int MaxDepth = 32;
    private const int MaxVisits = 250_000;
    private const int MaxRoutes = 10_000;
    private const byte AudioNodeDomain = 10;
    private readonly Dictionary<uint, MusicNode> nodes = [];
    private readonly Dictionary<uint, MusicTrack> tracks = [];
    private readonly Dictionary<uint, HashSet<uint>> children = [];
    private readonly Dictionary<uint, List<MusicClip>> clips = [];
    private readonly HashSet<uint> active = [];
    private readonly List<RouteStep> path = [];
    private int visits;
    private bool stopped;

    public void Resolve()
    {
        // Object roles matter. Events, actions and audio nodes have distinct lookup domains.
        var events = new Dictionary<uint, MusicEvent>();
        var actions = new Dictionary<uint, MusicAction>();
        var nonMusicTargets = new HashSet<uint>();
        var duplicates = new HashSet<(byte Domain, uint Id)>();
        var seen = new HashSet<(byte Domain, uint Id)>();
        foreach (var obj in report.Objects)
        {
            token.ThrowIfCancellationRequested();
            if (obj.Type is 2 or 5 or 6 or 7 or 9)
                nonMusicTargets.Add(obj.ObjectId);
            else if (!obj.IsMusic && obj.Type is not (3 or 4))
                continue;
            var key = (obj.Type is 3 or 4 ? obj.Type : AudioNodeDomain, obj.ObjectId);
            if (!seen.Add(key) && duplicates.Add(key))
                Warn($"Ambiguous repeated {obj.TypeName} ID {obj.ObjectId}. Excluding from routes.", obj.Offset);
        }

        foreach (var item in music.Events)
            if (!duplicates.Contains((4, item.Id)))
                events.Add(item.Id, item);
        foreach (var action in music.Actions)
            if (!duplicates.Contains((3, action.Id)))
                actions.Add(action.Id, action);
        foreach (var node in music.Nodes)
        {
            if (duplicates.Contains((AudioNodeDomain, node.Id)))
                continue;
            nodes.Add(node.Id, node);
            children.Add(node.Id, node.Children.ToHashSet());
        }
        foreach (var track in music.Tracks)
            if (!duplicates.Contains((AudioNodeDomain, track.Id)))
                tracks.Add(track.Id, track);

        var sources = report.Sources.ToLookup(s => (s.TrackId, s.SourceId));
        foreach (var clip in report.Clips)
        {
            token.ThrowIfCancellationRequested();
            if (!tracks.ContainsKey(clip.TrackId) || clip.SourceId == 0)
                continue;
            var matches = sources[(clip.TrackId, clip.SourceId)];
            if (!matches.Any())
                continue; // already diagnosed while reading the track
            if (matches.Skip(1).Any())
            {
                Warn($"Track {clip.TrackId} has ambiguous source {clip.SourceId}.", clip.Offset);
                continue;
            }
            if (!clips.TryGetValue(clip.TrackId, out var list))
                clips.Add(clip.TrackId, list = []);
            list.Add(clip);
        }

        ValidateLinks();
        foreach (var action in actions.Values)
            if (!nodes.ContainsKey(action.TargetId) && !nonMusicTargets.Contains(action.TargetId))
                Warn($"{action.Kind} {action.Id} target {action.TargetId} is unresolved in this bank.", action.TargetOffset);

        foreach (var item in events.Values)
        {
            foreach (uint id in item.ActionIds)
            {
                token.ThrowIfCancellationRequested();
                if (!actions.TryGetValue(id, out var action))
                    Warn($"Event {item.Id} action {id} is unresolved or unsupported.", item.Offset);
                else if (action.Kind == "Play" && nodes.TryGetValue(action.TargetId, out var target))
                    Visit(item.Id, id, target);
                if (stopped)
                    return;
            }
        }
    }

    private void ValidateLinks()
    {
        foreach (var node in nodes.Values)
        {
            token.ThrowIfCancellationRequested();
            foreach (uint child in node.Children)
            {
                uint? parent = node.Timing != null
                    ? tracks.GetValueOrDefault(child)?.ParentId
                    : nodes.GetValueOrDefault(child)?.ParentId;
                if (parent == null)
                    Warn($"{node.Kind} {node.Id} child {child} is unresolved or the wrong type.", node.Offset);
                else if (parent != node.Id)
                    Warn($"{node.Kind} {node.Id} child {child} declares parent {parent}.", node.Offset);
            }
            foreach (var choice in node.Switch?.Choices ?? [])
                if (!children[node.Id].Contains(choice.TargetId))
                    Warn($"Switch {node.Id} key {choice.Key} targets unlisted child {choice.TargetId}. Route unresolved.", choice.Offset + 4);
            foreach (var entry in node.Playlist)
                if (entry.SegmentId != 0 && (!children[node.Id].Contains(entry.SegmentId)
                    || nodes.GetValueOrDefault(entry.SegmentId)?.Timing == null))
                    Warn($"Playlist {node.Id} item {entry.ItemId} has unresolved segment {entry.SegmentId}.", entry.Offset);
        }
    }

    // Count visits as well as output paths. A branching graph can have exponentially many dead ends.
    private bool Continue(long offset)
    {
        token.ThrowIfCancellationRequested();
        if (stopped)
            return false;
        if (++visits <= MaxVisits && music.Routes.Count < MaxRoutes)
            return true;
        stopped = true;
        diagnose(new(Severity.Error, "Music traversal limit reached. Routes are incomplete.", "HIRC", offset));
        return false;
    }

    private void Visit(uint eventId, uint actionId, MusicNode node)
    {
        if (!Continue(node.Offset))
            return;
        if (path.Count >= MaxDepth || !active.Add(node.Id))
        {
            Warn($"Cycle or depth limit at music node {node.Id}. Path stopped.", node.Offset);
            return;
        }

        if (node.Timing is { } timing)
        {
            foreach (uint track in node.Children)
            {
                if (!Continue(node.Offset))
                    break;
                if (!clips.TryGetValue(track, out var list))
                    continue;
                foreach (var clip in list)
                {
                    if (!Continue(clip.Offset))
                        break;
                    double start = clip.PlayAtMs + clip.BeginTrimMs;
                    double end = clip.PlayAtMs + clip.SourceDurationMs + clip.EndTrimMs;
                    bool valid = double.IsFinite(start) && double.IsFinite(end) && end >= start;
                    if (!valid)
                        Warn($"Invalid calculated clip window on track {track}.", clip.Offset);
                    music.Routes.Add(new(eventId, actionId, path.ToArray(), node.Id, track, clip.SourceId,
                        clip.Offset, valid ? start : null, valid ? end : null, clip.SourceDurationMs,
                        timing.DurationMs, timing.CueSpanMs));
                }
            }
        }
        else if (node.Switch is { } tree)
        {
            foreach (var choice in tree.Choices)
            {
                if (!Continue(choice.Offset))
                    break;
                Follow(choice.TargetId, new(node.Id, choice.Key, null));
            }
        }
        else
        {
            foreach (var entry in node.Playlist)
            {
                if (!Continue(entry.Offset))
                    break;
                if (entry.SegmentId != 0 && nodes.GetValueOrDefault(entry.SegmentId)?.Timing != null)
                    Follow(entry.SegmentId, new(node.Id, null, entry.ItemId));
            }
        }
        active.Remove(node.Id);

        void Follow(uint child, RouteStep step)
        {
            if (!children[node.Id].Contains(child) || !nodes.TryGetValue(child, out var next))
                return;
            path.Add(step);
            Visit(eventId, actionId, next);
            path.RemoveAt(path.Count - 1);
        }
    }

    private void Warn(string message, long offset) => diagnose(new(Severity.Warning, message, "HIRC", offset));
}

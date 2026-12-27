using System.Runtime.CompilerServices;

namespace Reprise.Core;

/// <summary>All times are nominal milliseconds, before game commands and playback-speed changes.</summary>
public sealed record TimingProposal(double SourceDurationMs, double ClipEndMs, double SegmentDurationMs,
    double EntryMs, double ExitMs);

public sealed record PartPreview(uint SourceId, uint SegmentId, uint TrackId, MediaStatus OriginalMediaStatus,
    WemMetadata? OriginalMedia, long StartSample, long EndSampleExclusive, double ReplacementDurationMs,
    double SourceDurationMs, double SourceDeltaMs, double ClipStartMs, double ClipEndMs,
    double SegmentDurationMs, double? EntryMs, double? ExitMs, double PotentialCutoffMs, double PotentialSilenceMs,
    TimingProposal? Proposed, string? ProposalBlocked);

public sealed record LoopSetting(uint ItemId, short StoredLoop, short ProposedLoop);

/// <summary>Models a continuous two-segment playlist with both leaves played once per group iteration.</summary>
public sealed record SequencePreview(uint PlaylistId, uint SwitchKey, long SplitSample, double SplitMs,
    LoopSetting Group, LoopSetting Intro, LoopSetting Theme);

public sealed record SimulationReport(string BankPath, uint SourceId, ReplacementReport? Replacement,
    PartPreview? Main, PartPreview? Intro, SequencePreview? Sequence, IReadOnlyList<string> Warnings,
    string? Error)
{
    internal bool SingleFileLoop { get; init; }
    public bool HasErrors => Error != null;
}

public static class ReplacementSimulator
{
    public static async IAsyncEnumerable<SimulationReport> SimulateAsync(string bankPath, uint sourceId,
        string replacementPath, uint? introId = null, string? mediaRoot = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        bool found = false;
        await foreach (var bank in MediaInspector.InspectAsync(bankPath, mediaRoot, cancellationToken))
        {
            if (bank.HasErrors)
            {
                found = true;
                yield return Failure(bank.Path, sourceId, null,
                    bank.Diagnostics.First(d => d.Severity == Severity.Error).Message);
                continue;
            }
            if (bank.Music == null || !bank.Music.Routes.Any(r => r.SourceId == sourceId))
                continue;

            found = true;
            await foreach (var audio in ReplacementAudioInspector.InspectAsync(replacementPath, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (audio.Metadata == null)
                {
                    yield return Failure(bank.Path, sourceId, audio, audio.Diagnostic!.Message);
                    continue;
                }
                SimulationReport result;
                try
                {
                    result = Preview(bank, sourceId, introId, audio);
                }
                catch (InvalidDataException ex)
                {
                    result = Failure(bank.Path, sourceId, audio, ex.Message);
                }
                yield return result;
            }
        }
        if (!found)
            yield return Failure(bankPath, sourceId, null, $"No resolved Play route for source {sourceId}. Inspect with --music.");
    }

    private static SimulationReport Failure(string path, uint id, ReplacementReport? audio, string message) =>
        new(path, id, audio, null, null, null, [], message);

    private sealed record Target(MusicRoute Route, MusicNode Segment, MusicClip Clip,
        MediaStatus Status, WemMetadata? Original, bool Shared, bool SizeOnlyMismatch);

    private static Target Resolve(BankReport bank, uint source)
    {
        var music = bank.Music!;
        var media = bank.MediaAnalysis!;
        var candidates = media.Comparisons.Where(c => c.SourceId == source).Take(2).ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException($"Source {source} needs exactly one resolved Play route in this bank.");

        var match = candidates[0];
        var route = music.Routes[match.RouteIndex];
        var node = music.Nodes.Single(n => n.Id == route.SegmentId);
        var clip = bank.Clips.Single(c => c.Offset == route.ClipOffset);
        var lookup = media.Lookups.Single(l => l.SourceId == source && l.StreamType == match.StreamType);
        var track = music.Tracks.Single(t => t.Id == route.TrackId);
        bool shared = node.Children.Count != 1 || track.ParentId != node.Id ||
            bank.Clips.Count(c => c.TrackId == route.TrackId) != 1 ||
            bank.Sources.Count(s => s.SourceId == source) != 1 ||
            music.Nodes.Count(n => n.Timing != null && n.Children.Contains(route.TrackId)) != 1;
        bool sizeOnly = match is { StreamType: 0, Status: MediaStatus.Mismatch, SizeMatches: false,
            CodecMatches: true, DurationDeltaMs: 0 } && lookup is { Files.Count: 1, EmbeddedOffsets.Count: 0,
            Selected.Metadata: { FormatTag: 0xFFFF, Loop: null } };
        return new(route, node, clip, match.Status, lookup.Selected?.Metadata, shared, sizeOnly);
    }

    internal static SimulationReport Preview(BankReport bank, uint sourceId, uint? introId, ReplacementReport audio,
        long? customSplit = null)
    {
        var metadata = audio.Metadata!;
        var main = Resolve(bank, sourceId);
        var warnings = new List<string>
        {
            "Fixed clip window at normal speed. Seek, automation, transitions and game commands can change playback."
        };
        if (bank.Music!.Actions.Any(a => a.Kind == "Seek"))
            warnings.Add("This bank contains Seek actions. Their runtime use is unknown.");

        long split = 0;
        PartPreview? intro = null;
        SequencePreview? sequence = null;
        if (introId is uint id)
        {
            var first = Resolve(bank, id);
            sequence = PlanSequence(bank.Music, first, main, metadata, customSplit);
            split = sequence.SplitSample;
            intro = Compare(first, metadata, 0, split, warnings);
            warnings.Add(customSplit.HasValue ? "Custom intro length. In-game playback is unverified." :
                "The split preserves the original intro length to the nearest input frame. Musical alignment and seamless playback are unverified.");
        }

        bool single = introId == null && customSplit.HasValue;
        if (single && (!IntroPlaylist.Supports(bank, sourceId) || customSplit < 0 || customSplit >= metadata.SampleCount))
            throw new InvalidDataException("Choose a valid return point on a supported single-song playlist.");
        if (single)
        {
            warnings.Add("Experimental single-file entry cue. First-pass and repeat behavior need in-game testing.");
            if (bank.Music.Tracks.Single(t => t.Id == main.Route.TrackId).Automations.Count != 0)
                warnings.Add("Original clip fades and gain automation are set to unity on the replacement.");
        }
        var theme = Compare(main, metadata, split, metadata.SampleCount, warnings, single ? customSplit : null);
        if (intro != null && (intro.Proposed == null || theme.Proposed == null))
        {
            sequence = null;
            intro = WithholdPair(intro);
            theme = WithholdPair(theme);
            warnings.Add("The paired timing proposal is incomplete. No timing or loop change is proposed.");
        }
        return new(bank.Path, sourceId, audio, theme, intro, sequence, warnings, null) { SingleFileLoop = single };
    }

    private static PartPreview WithholdPair(PartPreview part) =>
        part with { Proposed = null, ProposalBlocked = part.ProposalBlocked ?? "The other part cannot be adjusted." };

    private static PartPreview Compare(Target target, ReplacementMetadata audio, long start, long end,
        List<string> warnings, long? returnFrame = null)
    {
        var route = target.Route;
        var timing = target.Segment.Timing!;
        var clip = target.Clip;
        if (route.ClipStartMs is not double clipStart || route.ClipEndMs is not double clipEnd ||
            !double.IsFinite(clipEnd - clipStart))
            throw new InvalidDataException($"Source {route.SourceId} has no usable clip window.");
        double replacement = (end - start) * 1000.0 / audio.SampleRateHz;
        double delta = replacement - route.SourceDurationMs;
        if (target.Status != MediaStatus.Matched)
            warnings.Add($"Source {route.SourceId} original WEM status is {target.Status}. Comparison uses bank timing only.");
        if (target.Original is { } original &&
            (original.SampleRateHz != audio.SampleRateHz || original.Channels != audio.Channels))
            warnings.Add($"Source {route.SourceId} has a different sample rate or channel count. Conversion is not simulated.");

        // Keep both signed trims and the original start. A very short file can exhaust the entire slot.
        double newEnd = clipEnd + delta;
        double newSegment = timing.DurationMs + delta;
        double? newExit = timing.ExitCandidateMs + delta;
        // The replacement has already been cut at B. Original trims and cue margins
        // describe the old recording and do not apply to the new full-span clip.
        double entry = timing.EntryCandidateMs ?? 0;
        if (returnFrame is long frame)
        {
            entry = frame * 1000d / audio.SampleRateHz;
            newEnd = newSegment = replacement;
            newExit = replacement;
            clipStart = 0;
        }
        string? blocked = null;
        // A full single-WEM conversion replaces the size field from the verified encoder output.
        // Bank-only edits and ordinary simulation must still refuse a mismatching source.
        if (returnFrame.HasValue && target.SizeOnlyMismatch)
            warnings.Add($"Source {route.SourceId} original byte count differs. Conversion verifies and replaces the full media size.");
        if (target.Status is not (MediaStatus.Matched or MediaStatus.Missing) &&
            !(returnFrame.HasValue && target.SizeOnlyMismatch))
            blocked = "Original media is ambiguous, unsupported or inconsistent.";
        else if (target.Shared)
            blocked = "Shared media, parent conflict or multiple tracks/clips need manual review.";
        else if (timing.Markers.Count != 2)
            blocked = "Exactly two ordered cue candidates are required.";
        else if (clip.BeginTrimMs < 0 || clip.EndTrimMs > 0 || clip.EventId != 0)
            blocked = "Repeat trims or event clips are outside this timing model.";
        else if (!double.IsFinite(newEnd) || !double.IsFinite(newSegment) || !double.IsFinite(newExit!.Value) ||
            newEnd <= clipStart || newSegment <= 0 || newExit <= entry || newExit > newSegment)
            blocked = "The replacement cannot accommodate the original trims or cue boundaries.";

        var proposal = blocked == null ? new TimingProposal(replacement, newEnd, newSegment,
            entry, newExit!.Value) : null;
        return new(route.SourceId, route.SegmentId, route.TrackId, target.Status, target.Original,
            start, end, replacement, route.SourceDurationMs, delta, clipStart, clipEnd, timing.DurationMs,
            timing.EntryCandidateMs, timing.ExitCandidateMs, Math.Max(0, delta),
            Math.Min(Math.Max(0, -delta), clipEnd - clipStart), proposal, blocked);
    }

    private static SequencePreview PlanSequence(MusicHierarchy music, Target first, Target main,
        ReplacementMetadata audio, long? customSplit)
    {
        var a = first.Route;
        var b = main.Route;
        if (a.SourceId == b.SourceId || a.EventId != b.EventId || a.ActionId != b.ActionId ||
            a.Steps is not [var switchA, var itemA] || b.Steps is not [var switchB, var itemB] ||
            switchA != switchB || switchA.SwitchKey is not uint key || itemA.ContainerId != itemB.ContainerId)
            throw new InvalidDataException("Choose distinct intro and theme sources under the same switch and playlist.");

        var playlist = music.Nodes.Single(n => n.Id == itemA.ContainerId);
        if (playlist.Playlist is not [var group, var intro, var theme] || group.Mode != 0 ||
            group.ChildCount != 2 || group.Loop != 1 || intro.Loop != 1 || theme.Loop != 0 ||
            group.SegmentId != 0 || intro.Mode != -1 || theme.Mode != -1 ||
            intro.ItemId == theme.ItemId || group.ItemId == intro.ItemId || group.ItemId == theme.ItemId ||
            intro.ItemId != itemA.PlaylistItemId || theme.ItemId != itemB.PlaylistItemId ||
            intro.SegmentId != a.SegmentId || theme.SegmentId != b.SegmentId ||
            playlist.Playlist.Any(i => i.LoopMin != 0 || i.LoopMax != 0 || i.Shuffle) ||
            playlist.Children.Count != 2 || playlist.ParentId != switchA.ContainerId ||
            first.Segment.ParentId != playlist.Id || main.Segment.ParentId != playlist.Id)
            throw new InvalidDataException("Expected an ordered continuous playlist with a one-shot intro and repeating theme.");

        if (playlist.Rules is not [var rule] || rule.SyncType != 7 || rule.EntryType != 0 ||
            rule.MatchCueName || rule.JumpType != 0 || rule.JumpToId != 0 ||
            rule.SourceCueFilter != 0 || rule.DestinationCueFilter != 0 ||
            rule.SourceIds is not [uint.MaxValue] || rule.DestinationIds is not [uint.MaxValue] ||
            rule.FadeIn.DurationMs != 0 || rule.FadeOut.DurationMs != 0 ||
            rule.FadeIn.OffsetMs != 0 || rule.FadeOut.OffsetMs != 0 ||
            !FullSpan(first) || !FullSpan(main))
            throw new InvalidDataException("Paired previews require full-span clips, boundary cues and a zero-fade exit-marker transition.");

        double frames = customSplit ?? (a.SegmentDurationMs * audio.SampleRateHz / 1000.0);
        if (frames < 0.5 || frames >= audio.SampleCount - 0.5)
            throw new InvalidDataException("Replacement must contain both the intro and at least one theme frame.");
        long split = (long)Math.Round(frames, MidpointRounding.AwayFromZero);
        return new(playlist.Id, key, split, split * 1000.0 / audio.SampleRateHz,
            new(group.ItemId, group.Loop, 0), new(intro.ItemId, intro.Loop, 1), new(theme.ItemId, theme.Loop, 1));
    }

    // Nao's theme and Kai's intro end 0.008 and 0.013 ms before the segment boundary.
    // Accept less than one 48 kHz reference frame of post-exit time. Compare keeps
    // the exact cue margin by shifting both positions by the same duration delta.
    private const double ExitMarginLimitMs = 1000d / 48000;

    private static bool FullSpan(Target target) =>
        FullSpan(target.Clip, target.Segment.Timing, target.Route.SourceDurationMs);

    internal static bool FullSpan(MusicClip clip, SegmentTiming? segment, double durationMs) =>
        clip is { PlayAtMs: 0, BeginTrimMs: 0, EndTrimMs: 0 } &&
        segment is { Markers.Count: 2, EntryCandidateMs: 0 } timing &&
        timing.ExitCandidateMs is double exit && exit > 0 &&
        timing.DurationMs - exit is >= 0 and < ExitMarginLimitMs &&
        Math.Abs(durationMs - timing.DurationMs) <= MediaInspector.DurationToleranceMs;
}

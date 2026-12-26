namespace Reprise.Core;

/// <summary>Bank-local v145 observations. IDs in different roles can share a numeric value.</summary>
public sealed class MusicHierarchy
{
    public List<MusicEvent> Events { get; } = [];
    public List<MusicAction> Actions { get; } = [];
    public List<MusicNode> Nodes { get; } = [];
    public List<MusicTrack> Tracks { get; } = [];
    public List<MusicRoute> Routes { get; } = [];
}

public sealed record MusicEvent(uint Id, IReadOnlyList<uint> ActionIds, long Offset);
public sealed record MusicAction(uint Id, ushort Opcode, string Kind, uint TargetId, long TargetOffset,
    uint? BankId, SeekParameters? Seek);
public sealed record SeekParameters(bool RelativeToDuration, float Value, float Minimum, float Maximum,
    bool SnapToMarker, long ValueOffset);

public sealed record MusicTrack(uint Id, uint ParentId, byte Type, int LookAheadMs)
{
    public IReadOnlyList<ClipAutomation> Automations { get; init; } = [];
}

/// <summary>v145 clip-local automation. Point times are seconds, unlike segment times in milliseconds.</summary>
public sealed record ClipAutomation(uint ClipIndex, uint Type, IReadOnlyList<AutomationPoint> Points);
public sealed record AutomationPoint(float Seconds, float Value, uint Interpolation, long Offset);

public sealed record MusicMeter(double GridPeriodMs, double GridOffsetMs, float TempoBpm,
    byte BeatsPerBar, byte BeatValue, byte Flags);
public sealed record CurvePoint(float From, float To, uint Interpolation);
public sealed record ParameterCurve(uint ControlId, uint ParameterId, byte Scaling, IReadOnlyList<CurvePoint> Points);

public sealed record MusicNode(uint Id, uint ParentId, string Kind, IReadOnlyList<uint> Children,
    MusicMeter Meter, IReadOnlyList<ParameterCurve> Curves, long Offset)
{
    public SegmentTiming? Timing { get; init; }
    public IReadOnlyList<TransitionRule> Rules { get; init; } = [];
    public IReadOnlyList<PlaylistItem> Playlist { get; init; } = [];
    public SwitchTree? Switch { get; init; }
}

public sealed record MusicMarker(uint Id, double PositionMs, string Name, long Offset);

/// <summary>First and last markers are cue candidates. Their difference excludes pre-entry and post-exit.</summary>
public sealed record SegmentTiming(double DurationMs, long DurationOffset, IReadOnlyList<MusicMarker> Markers)
{
    public double? EntryCandidateMs => Markers.Count >= 2 ? Markers[0].PositionMs : null;
    public double? ExitCandidateMs => Markers.Count >= 2 ? Markers[^1].PositionMs : null;
    public double? CueSpanMs => ExitCandidateMs - EntryCandidateMs;
}

public sealed record Fade(int DurationMs, uint Curve, int OffsetMs);
public sealed record TransitionRule(long Offset, IReadOnlyList<uint> SourceIds, IReadOnlyList<uint> DestinationIds,
    Fade FadeOut, uint SyncType, uint SourceCueFilter, bool PlayPostExit, Fade FadeIn, uint DestinationCueFilter,
    uint JumpToId, ushort JumpType, ushort EntryType, bool PlayPreEntry, bool MatchCueName)
{
    internal long PreEntryOffset { get; init; }
    public string? SyncName => SyncType switch { 0 => "Immediate", 7 => "ExitMarker", _ => null };
}

public sealed record PlaylistItem(uint SegmentId, uint ItemId, uint ChildCount, int Mode, short Loop,
    short LoopMin, short LoopMax, uint Weight, ushort AvoidRepeat, bool UseWeight, bool Shuffle, long Offset);
public sealed record SwitchTree(bool ContinuePlayback, uint GroupId, byte GroupType, byte Mode,
    IReadOnlyList<SwitchChoice> Choices);
public sealed record SwitchChoice(uint Key, uint TargetId, ushort Weight, ushort Probability, long Offset);

public sealed record RouteStep(uint ContainerId, uint? SwitchKey, uint? PlaylistItemId);

/// <summary>One possible Play path to a locally declared clip source, not a runtime selection.</summary>
public sealed record MusicRoute(uint EventId, uint ActionId, IReadOnlyList<RouteStep> Steps,
    uint SegmentId, uint TrackId, uint SourceId, long ClipOffset, double? ClipStartMs, double? ClipEndMs,
    double SourceDurationMs, double SegmentDurationMs, double? CueSpanMs);

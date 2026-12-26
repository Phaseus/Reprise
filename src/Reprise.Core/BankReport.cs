namespace Reprise.Core;

public enum Severity { Warning, Error }

public sealed record Diagnostic(Severity Severity, string Message, string? Chunk, long? Offset);

/// <summary>Offsets are absolute bytes. Size excludes the eight-byte chunk header.</summary>
public sealed record BankChunk(string Tag, long Offset, uint Size, bool Recognized)
{
    public long PayloadOffset => Offset + 8;
}

/// <summary>DataOffset is relative to DATA. FileOffset is null for an unresolved range.</summary>
public sealed record MediaEntry(uint MediaId, uint DataOffset, uint Size, long? FileOffset);

public sealed record BankName(uint BankId, string Name);

/// <summary>Size includes the object ID but excludes the type and size fields.</summary>
public sealed record HircObject(byte Type, string? TypeName, uint ObjectId, long Offset, uint Size)
{
    public bool IsMusic => Type is >= 10 and <= 13;
}

public sealed record TrackSource(uint TrackId, uint SourceId, uint PluginId, byte StreamType,
    uint InMemorySize, byte Flags, long Offset);

/// <summary>Source timing recorded in the clip, independent of the segment's exit cue.</summary>
public sealed record MusicClip(uint TrackId, uint SubTrack, uint SourceId, uint EventId,
    double PlayAtMs, double BeginTrimMs, double EndTrimMs, double SourceDurationMs, long Offset);

public sealed class BankReport(string path)
{
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public long? FileSize { get; internal set; }
    public uint? Version { get; internal set; }
    public uint? BankId { get; internal set; }
    public List<BankChunk> Chunks { get; } = [];
    public List<MediaEntry> Media { get; } = [];
    public List<HircObject> Objects { get; } = [];
    public List<TrackSource> Sources { get; } = [];
    public List<MusicClip> Clips { get; } = [];
    public List<BankName> BankNames { get; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MusicHierarchy? Music { get; internal set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MediaAnalysis? MediaAnalysis { get; internal set; }
    public List<Diagnostic> Diagnostics { get; } = [];
    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);
}

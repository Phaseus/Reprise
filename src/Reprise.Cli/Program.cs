using System.Text.Json;
using System.Text.Json.Serialization;
using Reprise.Core;

const string usage = "Usage: Reprise.Cli inspect <file-or-directory> [--music] [--json]";
if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(usage);
    return 0;
}
if (args is not ["inspect", _, ..] || args.Skip(2).Any(a => a is not ("--json" or "--music")) ||
    args.Skip(2).Distinct().Count() != args.Length - 2 ||
    string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine(usage);
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter<Severity>() }
};
using var output = args.Contains("--json")
    ? new Utf8JsonWriter(Console.OpenStandardOutput(), new JsonWriterOptions { Indented = true })
    : null;
int exitCode = 0;
try
{
    output?.WriteStartArray();
    await foreach (var report in SoundBankInspector.InspectAsync(args[1], cancellation.Token, args.Contains("--music")))
    {
        if (output != null)
        {
            JsonSerializer.Serialize(output, report, options);
            await output.FlushAsync();
        }
        else
            PrintReport(report);

        if (report.HasErrors)
            exitCode = 1;
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Inspection cancelled.");
    exitCode = 130;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"Cannot inspect {args[1]}: {ex.Message}");
    exitCode = 1;
}
finally
{
    output?.WriteEndArray();
}
return exitCode;

static void PrintReport(BankReport report)
{
    Console.WriteLine(report.Path);
    Console.WriteLine($"  Bytes {report.FileSize?.ToString() ?? "unknown"}  " +
        $"Version {report.Version?.ToString() ?? "unknown"}  Bank ID {report.BankId?.ToString() ?? "unknown"}");
    foreach (var chunk in report.Chunks)
        Console.WriteLine($"  {chunk.Tag} @0x{chunk.Offset:X}  {chunk.Size} bytes{(chunk.Recognized ? "" : " (unknown)")}");
    foreach (var media in report.Media)
        Console.WriteLine($"  Media {media.MediaId}  DATA+{media.DataOffset}  {media.Size} bytes  " +
            $"file offset {media.FileOffset?.ToString() ?? "unresolved"}");
    if (report.Music is { } music)
        PrintMusic(music);
    else
        PrintInventory(report);
    foreach (var name in report.BankNames)
        Console.WriteLine($"  STID bank {name.BankId}  {JsonSerializer.Serialize(name.Name)}");
    foreach (var issue in report.Diagnostics)
    {
        string location = issue.Offset is long offset ? $" {issue.Chunk} @0x{offset:X}" : "";
        Console.WriteLine($"  {issue.Severity}{location}: {issue.Message}");
    }
}

static void PrintInventory(BankReport report)
{
    foreach (var obj in report.Objects)
        Console.WriteLine($"  HIRC @0x{obj.Offset:X}  type {obj.Type} ({obj.TypeName ?? "unknown"})  ID {obj.ObjectId}  {obj.Size} bytes");
    foreach (var source in report.Sources)
        Console.WriteLine($"  Track {source.TrackId}  source {source.SourceId}  stream type {source.StreamType}  " +
            $"in-memory size {source.InMemorySize} bytes");
    foreach (var clip in report.Clips)
        Console.WriteLine($"  Track {clip.TrackId}  clip source {clip.SourceId}  event {clip.EventId}  " +
            $"start {clip.PlayAtMs} ms  trims {clip.BeginTrimMs}, {clip.EndTrimMs} ms  source duration {clip.SourceDurationMs} ms");
}

static void PrintMusic(MusicHierarchy music)
{
    static string Ms(double? time) => time is null ? "unknown" : $"{time:0.######} ms";
    Console.WriteLine($"  Events {music.Events.Count}  Music nodes {music.Nodes.Count}  " +
        $"Tracks {music.Tracks.Count}  Candidate Play routes {music.Routes.Count}");
    foreach (var item in music.Events)
        Console.WriteLine($"  Event {item.Id} -> actions {string.Join(", ", item.ActionIds)}");
    foreach (var action in music.Actions)
    {
        string detail = action.Seek is { } seek
            ? $"  value {seek.Value}  relative to duration {seek.RelativeToDuration}"
            : $"  bank {action.BankId}";
        Console.WriteLine($"  {action.Kind} {action.Id} -> {action.TargetId}{detail}");
    }
    foreach (var route in music.Routes)
    {
        Console.Write($"  Event {route.EventId} -> Play {route.ActionId}");
        foreach (var step in route.Steps)
            Console.Write(step.SwitchKey is uint key ? $" -> switch {step.ContainerId} key {key}"
                : $" -> playlist {step.ContainerId} item {step.PlaylistItemId}");
        Console.WriteLine($" -> segment {route.SegmentId} -> track {route.TrackId} -> source {route.SourceId}");
        Console.WriteLine($"    Source {Ms(route.SourceDurationMs)}  clip window {Ms(route.ClipStartMs)} to {Ms(route.ClipEndMs)}" +
            $"  segment {Ms(route.SegmentDurationMs)}  cue span {Ms(route.CueSpanMs)}");
    }
    foreach (var node in music.Nodes)
    {
        Console.WriteLine($"  {node.Kind} {node.Id}  children {string.Join(", ", node.Children)}  " +
            $"stored meter {node.Meter.TempoBpm} BPM {node.Meter.BeatsPerBar}/{node.Meter.BeatValue}");
        if (node.Timing is { } timing)
        {
            Console.WriteLine($"    Duration {Ms(timing.DurationMs)}  candidate entry {Ms(timing.EntryCandidateMs)}" +
                $"  candidate exit {Ms(timing.ExitCandidateMs)}");
            foreach (var marker in timing.Markers)
                Console.WriteLine($"    Marker {marker.Id} {Ms(marker.PositionMs)} {JsonSerializer.Serialize(marker.Name)}");
        }
        if (node.Switch is { } tree)
            Console.WriteLine($"    Group {tree.GroupId}  choices {tree.Choices.Count}  continue playback {tree.ContinuePlayback}");
        foreach (var curve in node.Curves)
            Console.WriteLine($"    Control {curve.ControlId} -> parameter {curve.ParameterId}  points {curve.Points.Count}");
        foreach (var rule in node.Rules)
            Console.WriteLine($"    Transition {string.Join(",", rule.SourceIds)} -> {string.Join(",", rule.DestinationIds)}  " +
                $"{rule.SyncName ?? rule.SyncType.ToString()}  " +
                $"fade out {rule.FadeOut.DurationMs} ms  fade in {rule.FadeIn.DurationMs} ms  " +
                $"post-exit {rule.PlayPostExit}  pre-entry {rule.PlayPreEntry}");
        foreach (var item in node.Playlist)
            Console.WriteLine($"    Item {item.ItemId}  segment {item.SegmentId}  children {item.ChildCount}  loop {item.Loop}");
    }
}

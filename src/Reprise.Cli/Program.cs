using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using Reprise.Core;

bool linux = OperatingSystem.IsLinux();
string encoderOptions = linux ? "" : " (--wav2wem <executable> | --wwise-console <executable>)";
string usage = $"""
    Usage: Reprise.Cli inspect <bank-or-directory> [--music] [--media] [--media-root <directory>] [--json]
           Reprise.Cli wem <file-or-directory> [--json]
           Reprise.Cli audio <file-or-directory> [--json]
           Reprise.Cli simulate <bank-or-directory> <source-id> <audio-file-or-directory>
                               [--intro <source-id>] [--media-root <directory>] [--json]
           Reprise.Cli patch <bank> <source-id> <audio-file> (--dry-run | --output <new.bnk>)
                            [--intro <source-id> [--loop-full]] [--media-root <directory>] [--json]
           Reprise.Cli convert <bank> <source-id> <audio-file> --output <new-directory>
                              --ffmpeg <executable>{encoderOptions}
                              [--intro <source-id> [--loop-full]] [--media-root <directory>] [--json]
           Reprise.Cli package <conversion-directory> --original-bank <mus.bnk> --output <new.pak> [--json]
    """;
if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(usage);
    return 0;
}
uint sourceId = 0;
bool usesAudio = args.Length > 0 && args[0] is "simulate" or "patch" or "convert";
if (args is not ["inspect" or "wem" or "audio" or "simulate" or "patch" or "convert" or "package", _, ..] || !IsPath(args[1]) ||
    (usesAudio && (args.Length < 4 || !IsId(args[2], out sourceId) || !IsPath(args[3]))))
{
    Console.Error.WriteLine(usage);
    return 2;
}

string command = args[0];
uint? introId = null;
var flags = new HashSet<string>();
string? mediaRoot = null;
string? destination = null;
string? originalBank = null;
string? ffmpeg = null, console = null, wav2wem = null;
for (int i = usesAudio ? 4 : 2; i < args.Length; i++)
{
    string flag = args[i];
    bool allowed = flag switch
    {
        "--json" => true,
        "--music" or "--media" => command == "inspect",
        "--media-root" => command == "inspect" || usesAudio,
        "--intro" => usesAudio,
        "--output" => command is "patch" or "convert" or "package",
        "--original-bank" => command == "package",
        "--loop-full" => command is "patch" or "convert",
        "--dry-run" => command == "patch",
        "--ffmpeg" => command == "convert",
        "--wwise-console" or "--wav2wem" => command == "convert" && !linux,
        _ => false
    };
    if (!flags.Add(flag) || !allowed)
    {
        Console.Error.WriteLine(usage);
        return 2;
    }
    if (flag == "--intro")
    {
        if (++i >= args.Length || !IsId(args[i], out uint id) || id == sourceId)
        {
            Console.Error.WriteLine(usage);
            return 2;
        }
        introId = id;
    }
    if (flag is "--media-root" or "--output" or "--ffmpeg" or "--wwise-console" or "--wav2wem" or "--original-bank")
    {
        if (++i >= args.Length || !IsPath(args[i]))
        {
            Console.Error.WriteLine(usage);
            return 2;
        }
        switch (flag)
        {
            case "--output": destination = args[i]; break;
            case "--original-bank": originalBank = args[i]; break;
            case "--ffmpeg": ffmpeg = args[i]; break;
            case "--wwise-console": console = args[i]; break;
            case "--wav2wem": wav2wem = args[i]; break;
            default: mediaRoot = args[i]; break;
        }
    }
}

if ((command == "patch" && flags.Contains("--dry-run") == (destination != null)) ||
    (command == "package" && (destination == null || originalBank == null)) ||
    (command == "convert" && (destination == null || ffmpeg == null || !linux && (console == null) == (wav2wem == null))) ||
    (flags.Contains("--loop-full") && introId == null))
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
using var output = flags.Contains("--json")
    ? new Utf8JsonWriter(Console.OpenStandardOutput(), new JsonWriterOptions { Indented = true })
    : null;
int exitCode = 0;
try
{
    output?.WriteStartArray();
    if (command == "package")
    {
        var report = await OmegaStrikersPackage.CreateAsync(args[1], originalBank!, destination!, cancellation.Token);
        await WriteReport(report, PrintPackage, false);
    }
    else if (command == "convert")
    {
        var request = new ConversionRequest(args[1], sourceId, args[3], destination!, ffmpeg!, wav2wem ?? console ?? ffmpeg!,
            introId, flags.Contains("--loop-full"), mediaRoot,
            Encoder: linux ? WemEncoder.NativeVorbis : wav2wem == null ? WemEncoder.WwiseConsole : WemEncoder.Wav2Wem);
        var report = await ReplacementConverter.ConvertAsync(request, cancellation.Token);
        await WriteReport(report, PrintConversion, false);
    }
    else if (command == "patch")
    {
        var request = new BankPatchRequest(args[1], sourceId, args[3], destination, introId,
            flags.Contains("--loop-full"), mediaRoot);
        var report = await SoundBankWriter.PatchAsync(request, cancellation.Token);
        await WriteReport(report, PrintPatch, false);
    }
    else if (command == "audio")
    {
        await foreach (var report in ReplacementAudioInspector.InspectAsync(args[1], cancellation.Token))
            await WriteReport(report, PrintAudio, report.HasErrors);
    }
    else if (command == "simulate")
    {
        await foreach (var report in ReplacementSimulator.SimulateAsync(args[1], sourceId, args[3],
            introId, mediaRoot, cancellation.Token))
            await WriteReport(report, PrintSimulation, report.HasErrors);
    }
    else if (command == "wem")
    {
        await foreach (var report in WemInspector.InspectAsync(args[1], cancellation.Token))
            await WriteReport(report, PrintWem, report.HasErrors);
    }
    else
    {
        var banks = flags.Contains("--media") || mediaRoot != null
            ? MediaInspector.InspectAsync(args[1], mediaRoot, cancellation.Token)
            : SoundBankInspector.InspectAsync(args[1], cancellation.Token, flags.Contains("--music"));
        await foreach (var report in banks)
            await WriteReport(report, PrintReport, report.HasErrors);
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Operation cancelled.");
    exitCode = 130;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
{
    if (command is "patch" or "convert" or "package" && output != null)
        JsonSerializer.Serialize(output, new { hasErrors = true, error = ex.Message }, options);
    Console.Error.WriteLine($"Cannot {command} {args[1]}: {ex.Message}");
    exitCode = 1;
}
finally
{
    output?.WriteEndArray();
}
return exitCode;

static bool IsPath(string path) => !string.IsNullOrWhiteSpace(path) && !path.StartsWith("--", StringComparison.Ordinal);
static bool IsId(string value, out uint id) =>
    uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;

static void PrintPackage(PackageReport report)
{
    Console.WriteLine($"Verified Omega Strikers package: {report.OutputPath}");
    Console.WriteLine($"  {report.Size} bytes  SHA-256 {report.Sha256}");
    if (report.IntroId is uint intro)
        Console.WriteLine($"  Intro {intro}  {report.IntroMs:0.######} ms  " +
            (report.RepeatFullSong ? "Repeat full song" : "Repeat theme only"));
    Console.WriteLine($"  Main {report.SourceId}  {report.MainMs:0.######} ms");
    foreach (var file in report.Files)
        Console.WriteLine($"  {file.Path}  {file.Size} bytes  SHA-256 {file.Sha256}");
    foreach (string warning in report.Warnings)
        Console.WriteLine($"  Note: {warning}");
}

static void PrintConversion(ConversionReport report)
{
    Console.WriteLine($"Verified conversion: {report.OutputDirectory}");
    Console.WriteLine($"  {report.FormatBasis}");
    Console.WriteLine($"  PCM {report.Pcm.SampleRateHz} Hz  {report.Pcm.Channels} ch  {report.Pcm.SampleCount} frames");
    foreach (var part in report.Parts)
        Console.WriteLine($"  {part.Path}  [{part.StartFrame}, {part.EndFrameExclusive})  " +
            $"{part.Metadata.DurationMs:0.######} ms  {part.Size} bytes  SHA-256 {part.Sha256}");
    PrintPatch(report.Bank);
}

static void PrintPatch(BankPatchReport report)
{
    Console.WriteLine(report.DryRun ? "Dry run. No file written." : $"Verified bank copy: {report.OutputPath}");
    Console.WriteLine($"  Input {report.BankPath}  ID {report.BankId}  v{report.Version}");
    Console.WriteLine($"  Source {report.SourceId}  timing reference {report.ReplacementPath}");
    if (report.IntroId is uint intro)
        Console.WriteLine($"  Intro {intro}  split frame {report.SplitSample}  " +
            (report.RepeatFullSong ? "Repeat full song" : "Repeat map theme only (original)"));
    foreach (var change in report.Edits)
        Console.WriteLine($"  @{change.Offset}  {change.Field}  object {change.ObjectId}" +
            (change.ItemId == null ? "" : $"  item {change.ItemId}") + $"  {change.Before:R} -> {change.After:R}");
    Console.WriteLine($"  {report.Edits.Count} fields  {report.ChangedBytes} changed bytes  {report.FileSize} total bytes");
    Console.WriteLine($"  Original SHA-256 {report.SourceSha256}");
    Console.WriteLine($"  Expected SHA-256 {report.ExpectedSha256}");
    foreach (string warning in report.Warnings)
        Console.WriteLine($"  Note: {warning}");
}

static void PrintAudio(ReplacementReport report)
{
    Console.WriteLine(report.Path);
    if (report.Metadata is { } audio)
        Console.WriteLine($"  {audio.Codec}  {audio.Channels} ch  {audio.SampleRateHz} Hz  {audio.SampleCount} frames  " +
            $"{audio.DurationMs:0.######} ms  {audio.TimingBasis}");
    if (report.Diagnostic is { } issue)
        PrintDiagnostic(issue);
}

static void PrintSimulation(SimulationReport report)
{
    Console.WriteLine($"Read-only simulation for source {report.SourceId} in {report.BankPath}");
    if (report.Replacement is { } input)
        PrintAudio(input);
    if (report.Error != null)
    {
        if (report.Replacement?.Diagnostic == null)
            Console.WriteLine($"  Error: {report.Error}");
        return;
    }
    if (report.Intro != null)
        PrintPart("Intro", report.Intro);
    PrintPart(report.Intro == null ? "Clip" : "Theme", report.Main!);
    if (report.Sequence is { } sequence)
    {
        Console.WriteLine($"  Playlist {sequence.PlaylistId}  split at frame {sequence.SplitSample} ({sequence.SplitMs:0.######} ms)");
        Console.WriteLine("  Stored order    Intro -> Theme -> Theme ...");
        Console.WriteLine("  Proposed order  Intro -> Theme -> Intro -> Theme ...");
        Console.WriteLine("  Repeat the sequence, playing each item once per pass.");
        Console.WriteLine("  Use patch --dry-run to preview the original loop, or add --loop-full for this proposal.");
    }
    foreach (var warning in report.Warnings)
        Console.WriteLine($"  Note: {warning}");
}

static void PrintPart(string label, PartPreview part)
{
    Console.WriteLine($"  {label} {part.SourceId}  original WEM {part.OriginalMediaStatus}  " +
        $"replacement frames [{part.StartSample}, {part.EndSampleExclusive})");
    Console.WriteLine($"    Source {part.SourceDurationMs:0.######} -> {part.ReplacementDurationMs:0.######} ms  " +
        $"potential cutoff {part.PotentialCutoffMs:0.######} ms  potential silence {part.PotentialSilenceMs:0.######} ms");
    if (part.Proposed is { } timing)
        Console.WriteLine($"    Preview (ms)  clip end {part.ClipEndMs:0.######} -> {timing.ClipEndMs:0.######}  " +
            $"segment {part.SegmentDurationMs:0.######} -> {timing.SegmentDurationMs:0.######}  " +
            $"entry {timing.EntryMs:0.######}  exit {part.ExitMs:0.######} -> {timing.ExitMs:0.######}");
    else
        Console.WriteLine($"    Preview withheld. {part.ProposalBlocked}");
}

async Task WriteReport<T>(T report, Action<T> print, bool hasErrors)
{
    if (output != null)
    {
        JsonSerializer.Serialize(output, report, options);
        await output.FlushAsync();
    }
    else
        print(report);
    if (hasErrors)
        exitCode = 1;
}

static void PrintWem(WemReport report)
{
    Console.WriteLine(report.Path);
    if (report.Metadata is { } metadata)
    {
        Console.WriteLine($"  {metadata.Codec}  {metadata.Channels} ch  {metadata.SampleRateHz} Hz  " +
            $"{metadata.SampleCount} frames  {metadata.DurationMs:0.######} ms");
        if (metadata.Loop is { } loop)
            Console.WriteLine($"  Sample loop [{loop.StartSample}, {loop.EndSampleExclusive})");
    }
    if (report.Diagnostic is { } issue)
        PrintDiagnostic(issue);
}

static void PrintDiagnostic(Diagnostic issue)
{
    string location = issue.Offset is long offset ? $" {issue.Chunk} @0x{offset:X}" : "";
    Console.WriteLine($"  {issue.Severity}{location}: {issue.Message}");
}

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
        PrintMusic(music, report.MediaAnalysis);
    else
        PrintInventory(report);
    foreach (var name in report.BankNames)
        Console.WriteLine($"  STID bank {name.BankId}  {JsonSerializer.Serialize(name.Name)}");
    foreach (var issue in report.Diagnostics)
        PrintDiagnostic(issue);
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

static void PrintMusic(MusicHierarchy music, MediaAnalysis? media)
{
    static string Ms(double? time) => time is null ? "unknown" : $"{time:0.######} ms";
    var lookups = media?.Lookups.ToDictionary(item => (item.SourceId, item.StreamType));
    if (media != null)
        Console.WriteLine($"  WEM search {media.Root}  Files {media.DiscoveredFiles}  " +
            $"Matched routes {media.MatchedRoutes}  Unresolved routes {media.UnresolvedRoutes}");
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
    for (int i = 0; i < music.Routes.Count; i++)
    {
        var route = music.Routes[i];
        Console.Write($"  Event {route.EventId} -> Play {route.ActionId}");
        foreach (var step in route.Steps)
            Console.Write(step.SwitchKey is uint key ? $" -> switch {step.ContainerId} key {key}"
                : $" -> playlist {step.ContainerId} item {step.PlaylistItemId}");
        Console.WriteLine($" -> segment {route.SegmentId} -> track {route.TrackId} -> source {route.SourceId}");
        Console.WriteLine($"    Source {Ms(route.SourceDurationMs)}  clip window {Ms(route.ClipStartMs)} to {Ms(route.ClipEndMs)}" +
            $"  segment {Ms(route.SegmentDurationMs)}  cue span {Ms(route.CueSpanMs)}");
        if (media != null)
        {
            var result = media.Comparisons[i];
            var lookup = lookups![(route.SourceId, result.StreamType)];
            Console.Write($"    WEM {result.Status}");
            if (lookup.Selected is { Metadata: { } audio } selected)
            {
                Console.Write($"  {audio.Codec}  {audio.Channels} ch  {audio.SampleRateHz} Hz  " +
                    $"{audio.SampleCount} frames  {Ms(audio.DurationMs)}  delta {Ms(result.DurationDeltaMs)}  " +
                    $"{selected.Path} @0x{selected.Offset:X}");
                if (result.SizeMatches == false) Console.Write("  size mismatch");
                if (result.CodecMatches == false) Console.Write("  codec mismatch");
            }
            else if (result.Status == MediaStatus.Ambiguous)
                Console.Write($"  files {lookup.Files.Count}  embedded {lookup.EmbeddedOffsets.Count}");
            Console.WriteLine();
        }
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

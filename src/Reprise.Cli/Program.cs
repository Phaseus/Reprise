using System.Text.Json;
using System.Text.Json.Serialization;
using Reprise.Core;

const string usage = "Usage: Reprise.Cli inspect <file-or-directory> [--json]";
if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(usage);
    return 0;
}
if (args is not (["inspect", _] or ["inspect", _, "--json"]) ||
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
using var output = args.Length == 3
    ? new Utf8JsonWriter(Console.OpenStandardOutput(), new JsonWriterOptions { Indented = true })
    : null;
int exitCode = 0;
try
{
    output?.WriteStartArray();
    await foreach (var report in SoundBankInspector.InspectAsync(args[1], cancellation.Token))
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
    foreach (var obj in report.Objects)
        Console.WriteLine($"  HIRC @0x{obj.Offset:X}  type {obj.Type} ({obj.TypeName ?? "unknown"})  ID {obj.ObjectId}  {obj.Size} bytes");
    foreach (var source in report.Sources)
        Console.WriteLine($"  Track {source.TrackId}  source {source.SourceId}  stream type {source.StreamType}  " +
            $"in-memory size {source.InMemorySize} bytes");
    foreach (var clip in report.Clips)
        Console.WriteLine($"  Track {clip.TrackId}  clip source {clip.SourceId}  event {clip.EventId}  " +
            $"start {clip.PlayAtMs} ms  trims {clip.BeginTrimMs}, {clip.EndTrimMs} ms  source duration {clip.SourceDurationMs} ms");
    foreach (var name in report.BankNames)
        Console.WriteLine($"  STID bank {name.BankId}  {JsonSerializer.Serialize(name.Name)}");
    foreach (var issue in report.Diagnostics)
    {
        string location = issue.Offset is long offset ? $" {issue.Chunk} @0x{offset:X}" : "";
        Console.WriteLine($"  {issue.Severity}{location}: {issue.Message}");
    }
}

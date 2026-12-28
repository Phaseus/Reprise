using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Reprise.Desktop;

internal sealed record ReleaseNote(Version Version, string Text);
internal sealed record ReleaseHistory(ReleaseNote[] Notes, bool Complete);
internal sealed record UpdateResult(string Message, ReleaseNote? Latest = null, string? Download = null)
{
    public bool Available => Latest != null;
}

internal static class ReleaseChecker
{
    internal const string Releases = "https://github.com/Phaseus/Reprise/releases";
    private const string Api = "https://api.github.com/repos/Phaseus/Reprise/releases";
    private const int PageSize = 30;
    private static readonly Version Installed = typeof(ReleaseChecker).Assembly.GetName().Version!;
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,
        DefaultRequestHeaders =
        {
            UserAgent = { new("Reprise", Installed.ToString(3)) },
            Accept = { new("application/vnd.github.text+json") }
        }
    };

    private sealed record Asset([property: JsonPropertyName("name")] string? Name);
    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("assets")] Asset?[]? Assets,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("body_text")] string? Text,
        [property: JsonPropertyName("body")] string? Body)
    {
        public ReleaseNote? ToNote()
        {
            if (Tag == null || Draft || Prerelease ||
                !Regex.IsMatch(Tag, @"\Av?[0-9]+\.[0-9]+\.[0-9]+\z") ||
                !Version.TryParse(Tag.TrimStart('v'), out var version)) return null;
            string? text = (Text ?? Body)?.Trim();
            return new(version, string.IsNullOrEmpty(text) ? "No release notes provided." : text);
        }
    }

    internal static Task<ReleaseHistory> HistoryAsync(ReleaseNote latest, CancellationToken token) =>
        ReadHistoryAsync(Installed, latest, (page, cancellation) =>
            Client.GetStringAsync($"{Api}?per_page={PageSize}&page={page}", cancellation), token);

    internal static async Task<ReleaseHistory> ReadHistoryAsync(Version installed, ReleaseNote latest,
        Func<int, CancellationToken, Task<string>> fetch, CancellationToken token)
    {
        // Keep the advertised release visible even if a later request fails or GitHub publishes another build.
        var notes = new Dictionary<Version, ReleaseNote> { [latest.Version] = latest };
        bool complete = false;
        try
        {
            // Limit requests if a server keeps returning full pages. Publication order can differ from version order.
            const int maxPages = 20;
            for (int page = 1; page <= maxPages; page++)
            {
                token.ThrowIfCancellationRequested();
                string json = await fetch(page, token).ConfigureAwait(false);
                var releases = JsonSerializer.Deserialize<Release?[]>(json) ?? throw new JsonException();
                foreach (var release in releases)
                {
                    if (release?.ToNote() is not { } note) continue;
                    if (note.Version > installed && note.Version <= latest.Version)
                        notes[note.Version] = note;
                }
                if (releases.Length < PageSize)
                {
                    complete = true;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            System.Diagnostics.Trace.TraceWarning("Incomplete release history: {0}", ex.Message);
        }
        return new(notes.Values.OrderByDescending(n => n.Version).ToArray(), complete);
    }

    internal static async Task<UpdateResult> CheckAsync(CancellationToken token)
    {
        try
        {
            string json = await Client.GetStringAsync($"{Api}/latest", token).ConfigureAwait(false);
            return Evaluate(json, Installed, RuntimeInformation.RuntimeIdentifier);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return new($"Could not check GitHub for updates. Try again later or open Releases.\n\n{ex.Message}");
        }
    }

    internal static UpdateResult Evaluate(string json, Version installed, string platform)
    {
        var release = JsonSerializer.Deserialize<Release>(json);
        if (release?.ToNote() is not { } note)
            return new("Could not identify a stable version. Check Releases on GitHub.");

        var tag = release.Tag!;
        var latest = note.Version;
        string current = installed.ToString(3);
        if (latest <= installed) return new($"Reprise {current} is up to date.");

        string message = $"Reprise {latest} is available. You have {current}.";
        string? suffix = platform switch
        {
            "win-x64" => "win-x64.zip",
            "linux-x64" => "linux-x64.tar.gz",
            _ => null
        };
        if (suffix != null)
        {
            // Build the URL from known filenames and a numeric tag. Never launch a URL supplied by JSON.
            // Packaging always adds 'v', even when the GitHub tag is numeric.
            string version = tag.TrimStart('v');
            foreach (string name in new[] { $"Reprise-v{version}-{suffix}", $"Reprise-{version}-{suffix}", $"Reprise-{suffix}" })
                if (release.Assets?.Any(asset => asset?.Name == name) == true)
                    return new($"{message}\n\nDownload {name} and extract it into a new folder. Keep your current folder for your settings and projects.",
                        note, $"{Releases}/download/{tag}/{name}");
        }
        return new($"{message}\n\nNo matching download was found for {platform}. Check Releases for details.", note);
    }
}

public sealed partial class Workspace
{
    private readonly CancellationTokenSource updateLifetime = new();
    private Task? updateCheck;
    internal UpdateResult? Update { get; private set; }
    public bool UpdateAvailable => Update?.Available == true;

    internal Task CheckForUpdatesAsync()
    {
        if (updateCheck is { IsCompleted: false }) return updateCheck;
        return updateCheck = RefreshUpdateAsync();
    }

    private async Task RefreshUpdateAsync()
    {
        var token = updateLifetime.Token;
        var result = await ReleaseChecker.CheckAsync(token);
        if (token.IsCancellationRequested) return;
        Update = result;
        Changed(nameof(UpdateAvailable));
    }
}

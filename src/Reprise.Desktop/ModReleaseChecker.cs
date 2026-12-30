using System.Text.Json;
using System.Text.RegularExpressions;
using Reprise.Core;

namespace Reprise.Desktop;

/// <summary>Resolve only recognized download pages. Never send the supplied URL or its query to an API.</summary>
internal sealed class ModReleaseChecker
{
    private enum Site { GitHub, GameBanana, Thunderstore }
    private readonly Site site;
    private readonly string key;
    private readonly int modId;
    private static readonly string AppVersion = typeof(ModReleaseChecker).Assembly.GetName().Version!.ToString(3);

    private ModReleaseChecker(Site site, string key, int modId = 0) =>
        (this.site, this.key, this.modId) = (site, key, modId);

    internal string Provider => site.ToString();
    internal bool HasLatestPage => site == Site.GitHub;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,
        DefaultRequestHeaders =
        {
            UserAgent = { new("Reprise", AppVersion) }
        }
    };

    internal Uri LatestPage => site switch
    {
        Site.GitHub => new($"https://github.com/{key}/releases/latest"),
        Site.GameBanana => new($"https://gamebanana.com/mods/{modId}"),
        Site.Thunderstore => new($"https://thunderstore.io/package/{key}/"),
        _ => throw new InvalidOperationException()
    };

    internal static ModReleaseChecker? ForPage(string? page)
    {
        if (string.IsNullOrWhiteSpace(page) || page.Length > 2048 || page.Any(char.IsWhiteSpace) ||
            page.Contains('\\') || !Uri.TryCreate(page, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo != "") return null;
        switch (uri.Host.ToLowerInvariant())
        {
            case "github.com":
            case "www.github.com":
                var match = Regex.Match(uri.AbsolutePath,
                    @"\A/(?<repo>[A-Za-z0-9-]{1,39}/[A-Za-z0-9_.-]{1,100})(?:/releases(?:/latest(?:/download/.+)?|/(?:tag|download)/.+)?)?/?\z");
                return match.Success ? new(Site.GitHub, match.Groups["repo"].Value) : null;
            case "gamebanana.com":
            case "www.gamebanana.com":
                var mod = Regex.Match(uri.AbsolutePath, @"\A/mods/([1-9][0-9]{0,9})/?\z");
                return mod.Success && int.TryParse(mod.Groups[1].Value, out int id) ? new(Site.GameBanana, "", id) : null;
            case "thunderstore.io":
            case "www.thunderstore.io":
                // Community and version paths identify a page. Only the namespace and package identify the release feed.
                var package = Regex.Match(uri.AbsolutePath,
                    @"\A/(?:c/[A-Za-z0-9_-]{1,100}/p|package)/(?<package>[A-Za-z0-9_]{1,100}/[A-Za-z0-9_]{1,100})" +
                    @"(?:/(?:v/)?[0-9]+\.[0-9]+\.[0-9]+)?(?:/(?:versions|changelog))?/?\z");
                return package.Success ? new(Site.Thunderstore, package.Groups["package"].Value) : null;
            default:
                return null;
        }
    }

    private HttpRequestMessage CreateRequest()
    {
        if (site == Site.GitHub)
        {
            var github = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{key}/releases/latest");
            github.Headers.Accept.ParseAdd("application/vnd.github+json");
            return github;
        }
        if (site == Site.GameBanana)
            return new(HttpMethod.Get, $"https://gamebanana.com/apiv11/Mod/{modId}?_csvProperties=_idRow,_sVersion,_bIsObsolete");
        if (site == Site.Thunderstore)
            return new(HttpMethod.Get, $"https://thunderstore.io/api/experimental/package/{key}/");

        throw new InvalidOperationException("Unsupported mod update provider.");
    }

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private bool MatchesMod(JsonElement item, string field) =>
        Field(item, field) is { ValueKind: JsonValueKind.Number } id && id.TryGetInt32(out int value) && value == modId;

    private JsonElement VersionField(JsonElement root)
    {
        if (site == Site.Thunderstore)
        {
            var latest = Field(root, "latest");
            if (!MatchesPackage(root) || !MatchesPackage(latest) ||
                Field(root, "is_deprecated").ValueKind != JsonValueKind.False ||
                Field(latest, "is_active").ValueKind != JsonValueKind.True) return default;
            return Field(latest, "version_number");

            bool MatchesPackage(JsonElement item)
            {
                var publisher = Field(item, "namespace");
                var name = Field(item, "name");
                return publisher.ValueKind == JsonValueKind.String && name.ValueKind == JsonValueKind.String &&
                    $"{publisher.GetString()}/{name.GetString()}" == key;
            }
        }
        if (site == Site.GitHub)
            return Field(root, "draft").ValueKind == JsonValueKind.False &&
                Field(root, "prerelease").ValueKind == JsonValueKind.False ? Field(root, "tag_name") : default;
        if (site == Site.GameBanana)
            return MatchesMod(root, "_idRow") && Field(root, "_bIsObsolete").ValueKind == JsonValueKind.False
                ? Field(root, "_sVersion") : default;

        return default;
    }

    internal async Task<string> CheckAsync(string? current, CancellationToken token, HttpClient? client = null)
    {
        try
        {
            using var request = CreateRequest();
            using var response = await (client ?? Client).SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token),
                new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var tag = VersionField(document.RootElement);
            if (tag.ValueKind != JsonValueKind.String ||
                tag.GetString() is not { Length: > 0 and <= ModMetadata.MaxVersionLength } latest ||
                latest.Any(char.IsControl) || string.IsNullOrWhiteSpace(latest))
                return $"Could not verify a version on {Provider}. Check the download page.";
            return Compare(current, latest.Trim());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return $"{Provider} timed out. Try again later.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return $"No public release found on {Provider}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return $"Could not check {Provider}. Try again later or open the download page.";
        }
    }

    private string Compare(string? current, string latest)
    {
        var label = site == Site.GitHub ? $"Latest GitHub release · {latest}" : $"{Provider} version · {latest}";
        if (string.IsNullOrWhiteSpace(current)) return label;
        if (current == latest) return $"{label} · Matches this mod.";
        if (Numeric(current) is not { } local || Numeric(latest) is not { } remote)
            return $"{label} · Compare the version labels manually.";
        if (remote > local) return $"{label} · Newer version available.";
        return remote == local ? $"{label} · Matches this mod." : $"{label} · Your version is higher.";

        static Version? Numeric(string text)
        {
            if (!Regex.IsMatch(text, @"\A[vV]?[0-9]+(?:\.[0-9]+){0,3}\z")) return null;
            var parts = text.TrimStart('v', 'V').Split('.');
            return Version.TryParse(string.Join(".", parts.Concat(Enumerable.Repeat("0", 4 - parts.Length))), out var v) ? v : null;
        }
    }
}

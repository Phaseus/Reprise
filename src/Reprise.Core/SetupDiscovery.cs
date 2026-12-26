using System.Text.Json;

namespace Reprise.Core;

public sealed record ProfileOption(string Game, string Path);
public sealed record ToolPaths(string? Ffmpeg, string? Vgmstream, string? Console);

public static class SetupDiscovery
{
    public static (List<ProfileOption> Profiles, List<string> Errors) Presets(string applicationDirectory) =>
        Profiles(Path.Combine(applicationDirectory, "Config"), includeGames: true);

    public static (List<ProfileOption> Profiles, List<string> Errors) Profiles(string directory, bool includeGames = false)
    {
        List<ProfileOption> profiles = [];
        List<string> errors = [];
        if (!Directory.Exists(directory)) return (profiles, errors);
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = includeGames, MaxRecursionDepth = 1,
            AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string path in Directory.EnumerateFiles(directory, "*.json", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var profile = GameProfile.Load(path, null);
                profiles.Add(new(profile.Game, path));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        return (profiles, errors);
    }

    public static ToolPaths FindTools(IEnumerable<string> directories, IEnumerable<string> authoringRoots)
    {
        var paths = directories.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? Find(string name) => paths.Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
        var versions = new List<string>();
        foreach (string root in authoringRoots.Where(Path.IsPathFullyQualified).Where(Directory.Exists))
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            versions.AddRange(Directory.EnumerateDirectories(root, "Wwise *", options));
        }
        string? authoring = versions.OrderByDescending(dir =>
            Version.TryParse(Path.GetFileName(dir)[6..], out var version) ? version : null)
            .Select(dir => Path.Combine(dir, "Authoring", "x64", "Release", "bin", "WwiseConsole.exe"))
            .FirstOrDefault(File.Exists);
        return new(Find("ffmpeg.exe"), Find("vgmstream-cli.exe"), Find("WwiseConsole.exe") ?? authoring);
    }
}

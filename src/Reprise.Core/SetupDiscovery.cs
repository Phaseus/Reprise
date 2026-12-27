using System.Diagnostics;
using System.Text.Json;

namespace Reprise.Core;

public sealed record ProfileOption(string Game, string Path);
public sealed record ToolPaths(string? Ffmpeg, string? Vgmstream, string? Console, string? Wav2Wem = null);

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
        var consoles = versions.OrderByDescending(dir =>
            Version.TryParse(Path.GetFileName(dir)[6..], out var version) ? version : null)
            .Select(dir => Path.Combine(dir, "Authoring", "x64", "Release", "bin", "WwiseConsole.exe"));
        var candidates = paths.Select(dir => Path.Combine(dir, "WwiseConsole.exe")).Concat(consoles)
            .Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(Find("ffmpeg.exe"), Find("vgmstream-cli.exe"),
            candidates.FirstOrDefault(IsAuthoringInstall) ?? candidates.FirstOrDefault(), Find("wav2wem.exe"));
    }

    // Inspect local product resources without launching executables discovered on PATH.
    public static bool IsAuthoringInstall(string? console)
    {
        if (string.IsNullOrWhiteSpace(console) || !Path.IsPathFullyQualified(console) ||
            !Path.GetFileName(console).Equals("WwiseConsole.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(console)) return false;
        string directory = Path.GetDirectoryName(console)!;
        if (!File.Exists(Path.Combine(directory, "Wwise.exe")) || !File.Exists(Path.Combine(directory, "AKBase.dll")))
            return false;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(console);
            return info is { ProductName: "Wwise", CompanyName: "Audiokinetic Inc.", OriginalFilename: "WwiseConsole.exe" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public static WemEncoder DefaultEncoder(string? wav2wem, string? console) =>
        !File.Exists(wav2wem) && IsAuthoringInstall(console) ? WemEncoder.WwiseConsole : WemEncoder.Wav2Wem;
}

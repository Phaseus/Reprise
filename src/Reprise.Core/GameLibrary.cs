using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Reprise.Core;

public sealed record GameProfile(int SchemaVersion, string Game, Dictionary<uint, string> Titles,
    string? BankSha256 = null, IntroPair[]? Pairs = null, string? Source = null)
{
    public static GameProfile Load(string path, string? game)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Choose a profile smaller than 4 MiB.");
        var result = JsonSerializer.Deserialize<GameProfile>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false, MaxDepth = 8
        });
        if (result is not { SchemaVersion: 1, Titles: not null } ||
            string.IsNullOrWhiteSpace(result.Game) || result.Game.Length > 100 ||
            result.Game != result.Game.Trim() ||
            game != null && !string.Equals(result.Game, game, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Select a version 1 profile for {game}.");
        if (result.Titles.Any(p => p.Key == 0 || string.IsNullOrWhiteSpace(p.Value) || p.Value.Length > 180))
            throw new InvalidDataException("Every profile title needs a nonzero WEM ID and a short name.");
        if (result.Pairs is { Length: > 0 } pairs &&
            (result.BankSha256 is not { Length: 64 } || !result.BankSha256.All(char.IsAsciiHexDigit) ||
             pairs.Any(p => p == null || p.IntroId == 0 || p.ThemeId == 0 || p.IntroId == p.ThemeId ||
                 p.Name is { Length: > 180 } || p.Name != null && string.IsNullOrWhiteSpace(p.Name)) ||
             pairs.SelectMany(p => new[] { p.IntroId, p.ThemeId }).Distinct().Count() != pairs.Length * 2))
            throw new InvalidDataException("Configured pairs need a bank SHA-256 and distinct, nonzero IDs.");
        return result;
    }
}

public sealed record IntroPair(uint IntroId, uint ThemeId, string? Name = null);

public sealed record LibraryTrack(uint Id, string Title, string? AudioPath, string? BankPath,
    double? DurationMs, uint? IntroId, double? IntroMs, bool CanPackage, string? Issue, string? SetName = null)
{
    public bool CanCreateIntro { get; init; }
    public bool HasAutomation { get; init; }
    public string? PairExportIssue { get; init; }
    public string Label => $"WEM {Id}";
    public string Duration => DurationMs is double ms && ms is >= 0 and < 86400000
        ? $"{(int)(ms / 60000)}:{(int)(ms / 1000) % 60:00}" : "—";
}

public sealed record GameLibrary(IReadOnlyList<LibraryTrack> Tracks, IReadOnlyList<string> Warnings)
{
    public static async Task<GameLibrary> ScanAsync(string folder, GameProfile? profile,
        CancellationToken token = default)
    {
        var warnings = new List<string>();
        var tracks = new List<LibraryTrack>();
        var index = await Task.Run(() => Index(folder, token), token);
        if (index.Banks.Count != 0)
        {
            foreach (var path in index.Banks)
            {
                var bank = await Task.Run(() => SoundBankInspector.InspectFile(path, token, true), token);
                if (bank.HasErrors)
                {
                    warnings.Add($"{Path.GetFileName(path)}: {bank.Diagnostics.First(d => d.Severity == Severity.Error).Message}");
                    continue;
                }
                if (bank.Music is not { Routes.Count: > 0 } music)
                    continue;
                await using var input = File.OpenRead(path);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
                bool configured = hash.Equals(profile?.BankSha256, StringComparison.OrdinalIgnoreCase);
                if (!configured && profile?.Pairs is { Length: > 0 })
                    warnings.Add($"Loop presets disabled for {Path.GetFileName(path)}. The profile targets a different bank.");
                foreach (var group in music.Routes.GroupBy(r => r.SourceId))
                {
                    token.ThrowIfCancellationRequested();
                    var route = group.First();
                    uint? intro = null;
                    double? introMs = null;
                    string? pairIssue = null;
                    if (configured && profile?.Pairs?.FirstOrDefault(p => p.ThemeId == group.Key) is { } pair &&
                        group.Count() == 1 && route.Steps is [_, var step])
                    {
                        var first = music.Routes.Where(r => r.SourceId == pair.IntroId).ToArray();
                        var playlist = music.Nodes.FirstOrDefault(n => n.Id == step.ContainerId)?.Playlist;
                        if (first.Length == 1 && first[0].Steps is [_, var start] && start.ContainerId == step.ContainerId &&
                            playlist is [{ Loop: 1 }, { Loop: 1 } opening, { Loop: 0 } theme] &&
                            opening.SegmentId == first[0].SegmentId && theme.SegmentId == route.SegmentId)
                        {
                            intro = pair.IntroId;
                            introMs = first[0].SegmentDurationMs;
                            foreach (var part in new[] { first[0], route })
                            {
                                var clip = bank.Clips.Single(c => c.Offset == part.ClipOffset);
                                var segment = music.Nodes.Single(n => n.Id == part.SegmentId);
                                if (!ReplacementSimulator.FullSpan(clip, segment.Timing, part.SourceDurationMs) ||
                                    music.Tracks.Any(t => t.Id == part.TrackId && t.Automations.Count != 0))
                                {
                                    pairIssue = $"Preview only. WEM {part.SourceId} has timing or automation that paired export cannot preserve.";
                                    break;
                                }
                            }
                        }
                    }
                    Add(group.Key, path, route.SourceDurationMs, intro, introMs,
                        hash == OmegaStrikersPackage.OriginalSha256 && group.Count() == 1,
                        hash == OmegaStrikersPackage.OriginalSha256 && IntroPlaylist.Supports(bank, group.Key),
                        music.Tracks.Any(t => t.Id == route.TrackId && t.Automations.Count != 0), pairIssue);
                }
            }
        }
        // A media-only directory is still browsable. When music routes exist, omit unrelated voice and SFX files.
        if (tracks.Count == 0)
            foreach (uint id in index.Audio.Keys)
                Add(id, null, null, null, null, false);
        return new(tracks.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(), warnings);

        void Add(uint id, string? bank, double? duration, uint? intro, double? introMs, bool package, bool canCreateIntro = false, bool hasAutomation = false, string? pairIssue = null)
        {
            string title = profile?.Titles.GetValueOrDefault(id) ?? $"Track {id}";
            string? audio = null, issue = null;
            if (index.Audio.TryGetValue(id, out var choices))
            {
                int priority = choices.Min(c => c.Priority);
                var best = choices.Where(c => c.Priority == priority).ToArray();
                if (best.Length == 1)
                    audio = best[0].Path;
                else
                    issue = "More than one audio file matches this ID. Choose a narrower game folder.";
            }
            else
                issue = $"Missing original audio: {id}.wem. Add it under {folder} and rescan game audio.";
            var setName = intro.HasValue ? profile?.Pairs?.FirstOrDefault(p => p.ThemeId == id)?.Name : null;
            tracks.Add(new(id, title, audio, bank, duration, intro, introMs, package, issue, setName) { CanCreateIntro = canCreateIntro, HasAutomation = hasAutomation, PairExportIssue = pairIssue });
        }
    }

    private static (List<string> Banks, Dictionary<uint, List<(string Path, int Priority)>> Audio)
        Index(string folder, CancellationToken token)
    {
        var banks = new List<string>();
        var audio = new Dictionary<uint, List<(string, int)>>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint };
        int count = 0;
        foreach (string path in Directory.EnumerateFiles(folder, "*", options))
        {
            token.ThrowIfCancellationRequested();
            if (++count > 250000)
                throw new IOException("Choose a smaller folder with at most 250,000 files.");
            if (path.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase))
            {
                banks.Add(path);
                continue;
            }
            int priority = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".wem" => 0,
                ".wav" when path.EndsWith(".wem.wav", StringComparison.OrdinalIgnoreCase) => 2,
                ".wav" => 1,
                _ => -1
            };
            string key = Path.GetFileNameWithoutExtension(path);
            if (priority == 2)
                key = Path.GetFileNameWithoutExtension(key);
            if (priority < 0 || !uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0)
                continue;
            if (!audio.TryGetValue(id, out var paths))
                audio.Add(id, paths = []);
            paths.Add((path, priority));
        }
        return (banks, audio);
    }
}

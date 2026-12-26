using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Reprise.Core;

[JsonConverter(typeof(JsonStringEnumConverter<MediaStatus>))]
public enum MediaStatus { Matched, Missing, Ambiguous, Invalid, Mismatch, Unsupported }

/// <summary>One lookup per source ID and stream type. Embedded offsets refer to the inspected bank.</summary>
public sealed record MediaLookup(uint SourceId, byte StreamType, IReadOnlyList<string> Files,
    IReadOnlyList<long> EmbeddedOffsets, int InvalidEmbeddedEntries, WemReport? Selected);

/// <summary>RouteIndex indexes Music.Routes. Positive delta means the file is longer than the clip source.</summary>
public sealed record RouteComparison(int RouteIndex, uint SourceId, byte StreamType, MediaStatus Status,
    double? DurationDeltaMs, bool? SizeMatches, bool? CodecMatches);

public sealed record MediaAnalysis(string Root, int DiscoveredFiles, int NonNumericFiles,
    IReadOnlyList<MediaLookup> Lookups, IReadOnlyList<RouteComparison> Comparisons)
{
    public int MatchedRoutes => Comparisons.Count(c => c.Status == MediaStatus.Matched);
    public int UnresolvedRoutes => Comparisons.Count - MatchedRoutes;
}

/// <summary>Associates local media with complete, bank-local Play routes. No audio is decoded.</summary>
public static class MediaInspector
{
    public const double DurationToleranceMs = 0.001;

    public static async IAsyncEnumerable<BankReport> InspectAsync(string path, string? mediaRoot = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(mediaRoot ??
            (Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path))!));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"WEM search directory does not exist or is inaccessible: {root}");

        var index = await Task.Run(() => new MediaIndex(root, cancellationToken), cancellationToken);
        await foreach (var bank in SoundBankInspector.InspectAsync(path, cancellationToken, includeMusic: true))
        {
            if (bank.Music is { } music)
                bank.MediaAnalysis = await Task.Run(() => index.Match(bank, music, cancellationToken), cancellationToken);
            yield return bank;
        }
    }

    // Packaging replays a plan against a known bank. Nearby loose files may themselves be replacements.
    internal static MediaAnalysis MatchBankOnly(BankReport bank, CancellationToken token) =>
        new MediaIndex().Match(bank, bank.Music!, token);

    private sealed class MediaIndex
    {
        private const int MaxFiles = 250_000;
        private readonly Dictionary<uint, List<string>> files = [];
        private readonly string root;
        private readonly int fileCount;
        private readonly int nonNumeric;

        public MediaIndex() => root = string.Empty;

        public MediaIndex(string root, CancellationToken token)
        {
            this.root = root;
            foreach (string file in WemInspector.Discover(root, token))
            {
                if (++fileCount > MaxFiles)
                    throw new IOException($"More than {MaxFiles} WEM files. Choose a narrower media root.");
                if (WemInspector.NumericId(file) is not uint id)
                {
                    nonNumeric++;
                    continue;
                }
                if (!files.TryGetValue(id, out var list))
                    files.Add(id, list = []);
                list.Add(file);
            }
        }

        public MediaAnalysis Match(BankReport bank, MusicHierarchy music, CancellationToken token)
        {
            var embedded = bank.Media.ToLookup(entry => entry.MediaId);
            var sources = bank.Sources.ToLookup(source => (source.TrackId, source.SourceId));
            var lookups = new Dictionary<(uint, byte), MediaLookup>();
            var comparisons = new List<RouteComparison>();
            for (int i = 0; i < music.Routes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var route = music.Routes[i];
                // MusicResolver emits routes only for a unique, locally declared track source.
                var source = sources[(route.TrackId, route.SourceId)].Single();
                var key = (route.SourceId, source.StreamType);
                if (!lookups.TryGetValue(key, out var lookup))
                {
                    lookup = Resolve(bank.Path, source, embedded[route.SourceId], token);
                    lookups.Add(key, lookup);
                    if (lookup.Selected?.Diagnostic is { } issue)
                    {
                        const int maxDiagnostics = 256;
                        if (bank.Diagnostics.Count < maxDiagnostics)
                            bank.Diagnostics.Add(issue with
                            {
                                Message = $"Media {route.SourceId} ({lookup.Selected.Path}): {issue.Message}"
                            });
                        else if (bank.Diagnostics.Count == maxDiagnostics)
                            bank.Diagnostics.Add(new(Severity.Error, "Further WEM errors omitted. See media lookups.", null, null));
                    }
                }
                comparisons.Add(Compare(i, route, source, lookup));
            }

            return new(root, fileCount, nonNumeric, lookups.Values.ToArray(), comparisons);
        }

        private MediaLookup Resolve(string bank, TrackSource source, IEnumerable<MediaEntry> entries,
            CancellationToken token)
        {
            uint id = source.SourceId;
            var paths = files.GetValueOrDefault(id) ?? [];
            // A prefetch entry is a prefix, not a second full file. Never treat it as a complete WEM.
            var embedded = source.StreamType == 0 ? entries.ToArray() : [];
            long[] offsets = embedded.Where(e => e.FileOffset.HasValue).Select(e => e.FileOffset!.Value).ToArray();
            WemReport? selected = null;
            if (source.StreamType <= 2 && paths.Count + embedded.Length == 1)
            {
                if (paths.Count == 1)
                    selected = WemInspector.InspectFile(paths[0], token);
                else if (embedded[0].FileOffset is long offset)
                    selected = WemInspector.InspectRange(bank, id, offset, embedded[0].Size, token);
            }
            return new(id, source.StreamType, paths, offsets, embedded.Length - offsets.Length, selected);
        }
    }

    private static RouteComparison Compare(int index, MusicRoute route, TrackSource source, MediaLookup lookup)
    {
        RouteComparison Unresolved(MediaStatus status) =>
            new(index, route.SourceId, source.StreamType, status, null, null, null);

        if (source.StreamType > 2)
            return Unresolved(MediaStatus.Unsupported);
        if (lookup.InvalidEmbeddedEntries != 0)
            return Unresolved(MediaStatus.Invalid);
        if (lookup.Selected == null)
            return Unresolved(lookup.Files.Count + lookup.EmbeddedOffsets.Count == 0
                ? MediaStatus.Missing : MediaStatus.Ambiguous);
        if (lookup.Selected.Metadata is not { } metadata)
            return Unresolved(MediaStatus.Invalid);

        double delta = metadata.DurationMs - route.SourceDurationMs;
        bool? size = source.StreamType == 0 && source.InMemorySize != 0
            ? source.InMemorySize == lookup.Selected.Size : null;
        bool? codec = source.PluginId switch
        {
            0x00040001 => metadata.FormatTag == 0xFFFF,
            0x00010001 => metadata.FormatTag == 1,
            _ => null
        };
        var status = codec == null ? MediaStatus.Unsupported :
            codec == false || size == false || Math.Abs(delta) > DurationToleranceMs
                ? MediaStatus.Mismatch : MediaStatus.Matched;
        return new(index, route.SourceId, source.StreamType, status, delta, size, codec);
    }
}

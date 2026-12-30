using System.Security.Cryptography;

namespace Reprise.Core;

public sealed record MusicOption(uint Id, string Package, string Sha256, double DurationMs, uint? LinkedId, bool UsesBankEdits,
    long? ReturnFrame = null)
{
    public bool RepeatFullSong { get; init; }
}

/// <summary>Owns verified, temporary copies of the input media until the user finishes choosing tracks.</summary>
public sealed class MusicReconciler : IDisposable
{
    private sealed record Source(MusicOption Option, string Path, BankEdit[] Edits);
    private readonly List<Source> sources = [];
    private readonly List<string> mediaOnly = [];
    public IReadOnlyList<string> PackagesWithoutBank => mediaOnly;
    internal ModMetadata? ImportedDetails { get; private set; }
    private readonly DirectoryInfo work = Directory.CreateTempSubdirectory("Reprise-Merge-");
    private readonly string original;
    private readonly BankReport baseline;
    private readonly string referenceHash;

    private MusicReconciler(string path, BankReport bank, string hash) =>
        (original, baseline, referenceHash) = (path, bank, hash);

    public IEnumerable<MusicOption> Options => sources.Select(s => s.Option).OrderBy(o => o.Id);

    public static Task<MusicReconciler> OpenAsync(string bank, IEnumerable<string> paths, CancellationToken token = default) =>
        OpenAsync(bank, paths, OmegaStrikersPackage.OriginalSha256, token);

    internal string MediaPath(uint id) => sources.Single(s => s.Option.Id == id).Path;

    internal string MediaPath(MusicOption option) =>
        sources.SingleOrDefault(s => ReferenceEquals(s.Option, option))?.Path ??
            throw new InvalidDataException("Choose an audio version from the current set of Paks.");

    /// <summary>Decodes one candidate's WEM, independently of merge choices and bank playback rules.</summary>
    public async Task<PreviewAudio> PreviewAsync(MusicOption option, string vgmstream, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path = MediaPath(option);
        await using var input = File.OpenRead(path);
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != option.Sha256)
            throw new InvalidDataException("Temporary media changed. Reopen the mods.");
        return await PreviewAudio.LoadAsync(path, "", vgmstream, token);
    }

    internal static async Task<MusicReconciler> OpenAsync(string bank, IEnumerable<string> paths, string hash, CancellationToken token,
        bool importing = false)
    {
        string[] packages = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Take(65).ToArray();
        if (packages.Length < (importing ? 1 : 2) || packages.Length > 64 || packages.Any(p => !p.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Select 2–64 distinct audio Pak files.");
        await using var original = File.OpenRead(bank);
        if (Convert.ToHexString(await SHA256.HashDataAsync(original, token)) != hash)
            throw new InvalidDataException("Choose the supported original Omega Strikers mus.bnk.");
        var baseline = await SoundBankInspector.InspectAsync(original.Name, token, includeMusic: true).SingleAsync(token);
        if (baseline.HasErrors || baseline.Music == null) throw new InvalidDataException("Invalid original music bank.");
        baseline.MediaAnalysis = MediaInspector.MatchBankOnly(baseline, token);
        var session = new MusicReconciler(original.Name, baseline, hash);
        try
        {
            foreach (var path in packages)
            {
                string directory = session.work.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
                try { await session.ReadAsync(path, directory, original, token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
                {
                    throw new InvalidDataException($"{Path.GetFileName(path)} — {ex.Message}", ex);
                }
            }
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private async Task ReadAsync(string package, string directory, FileStream originalFile, CancellationToken token)
    {
        var ids = await PakV3.ReadMusicAsync(package, directory, originalFile.Length, token,
            details => ImportedDetails = details);
        string bank = Path.Combine(directory, "mus.bnk");
        var copy = File.Exists(bank)
            ? await MediaInspector.InspectAsync(bank, directory, token).SingleAsync(token) : null;
        if (copy != null && (copy.HasErrors || copy.Music == null || copy.MediaAnalysis == null))
            throw new InvalidDataException("Invalid bank or mismatched media.");
        var metadata = new Dictionary<uint, WemMetadata>();
        var sizes = new Dictionary<uint, uint>();
        foreach (uint id in ids)
        {
            var file = WemInspector.InspectFile(Path.Combine(directory, $"{id}.wem"), token);
            if (file.Metadata is not { FormatTag: 0xFFFF, Loop: null, Channels: 1 or 2,
                SampleRateHz: >= 8000 and <= 192000 } info || file.Size is not (> 0 and <= uint.MaxValue) ||
                baseline.Music!.Routes.Count(r => r.SourceId == id) != 1 ||
                baseline.Sources.Count(s => s.SourceId == id && s.PluginId == 0x00040001) != 1)
                throw new InvalidDataException($"Expected one matching Vorbis file for {id}.wem.");
            metadata.Add(id, info);
            sizes.Add(id, (uint)file.Size.Value);
        }

        var changes = new List<BankEdit>();
        var remaining = ids.ToHashSet();
        async Task Add(uint id, uint? linked, BankEdit[] edits, long? returnFrame = null, bool repeatFull = false)
        {
            string path = Path.Combine(directory, $"{id}.wem");
            await using var input = File.OpenRead(path);
            string digest = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
            var info = metadata[id];
            bool usesBank = linked != null || edits.Length != 0;
            if (usesBank && copy?.MediaAnalysis?.Comparisons.Count(c =>
                c.SourceId == id && c.Status == MediaStatus.Matched) != 1)
                throw new InvalidDataException($"Bank timing or size does not match {id}.wem.");
            var option = new MusicOption(id, package, digest, info.DurationMs, linked, usesBank, returnFrame) { RepeatFullSong = repeatFull };
            sources.Add(new(option, path, edits));
            remaining.Remove(id);
        }

        if (copy == null)
        {
            mediaOnly.Add(package);
            foreach (uint id in ids) await Add(id, null, []);
            return;
        }

        // A changed group loop belongs to both playlist entries. Never apply it to an unrelated theme.
        foreach (var node in copy.Music!.Nodes.Where(n => n.Playlist.Count == 3))
        {
            var before = baseline.Music!.Nodes.SingleOrDefault(n => n.Id == node.Id);
            if (before?.Playlist is not [{ Loop: 1 }, var opening, var theme]) continue;
            bool full = node.Playlist[0].Loop == 0;
            // A removed trim or flattened fade also needs both media even when the playlist loop is unchanged.
            // This only selects a candidate. VerifyBytesAsync still checks every byte.
            bool HasNormalizedClip(MusicRoute route)
            {
                if (!remaining.Contains(route.SourceId) ||
                    (route.SegmentId != opening.SegmentId && route.SegmentId != theme.SegmentId)) return false;
                if (baseline.Clips.Any(c => c.TrackId == route.TrackId && c.EndTrimMs != 0) &&
                    copy.Clips.Any(c => c.TrackId == route.TrackId && c.EndTrimMs == 0)) return true;
                return copy.Music.Tracks.Any(t => t.Id == route.TrackId &&
                    t.Automations.Any(c => c.Type == 4 && c.Points.Count == 3 && c.Points.All(p => p.Value == 1)));
            }
            if (!full && !baseline.Music.Routes.Any(HasNormalizedClip))
                continue;
            uint Find(uint segment)
            {
                var routes = baseline.Music.Routes.Where(r => r.SegmentId == segment && remaining.Contains(r.SourceId)).ToArray();
                return routes.Length == 1 ? routes[0].SourceId :
                    throw new InvalidDataException($"Playlist {node.Id} requires both intro and theme media.");
            }
            uint a = Find(opening.SegmentId), b = Find(theme.SegmentId);
            var first = metadata[a];
            var last = metadata[b];
            if (first.SampleRateHz != last.SampleRateHz || first.Channels != last.Channels)
                throw new InvalidDataException("Incompatible intro and theme formats.");
            var audio = new ReplacementMetadata("Vorbis", first.Channels, (int)first.SampleRateHz,
                (long)first.SampleCount + last.SampleCount, "Encoded WEM frames");
            var plan = ReplacementSimulator.Preview(baseline, b, a, new(directory, null, audio, null), first.SampleCount);
            var edits = BankPatchPlan.Create(baseline, plan, full, sizes);
            changes.AddRange(edits);
            await Add(a, b, edits, repeatFull: full);
            await Add(b, a, [], repeatFull: full);
        }
        foreach (uint id in remaining.ToArray())
        {
            // Mixed packages can include WEM-only overrides with different audio durations.
            // The complete bank comparison below still rejects any unexplained field changes.
            var route = baseline.Music!.Routes.Single(r => r.SourceId == id);
            long? returnFrame = IntroPlaylist.Detect(baseline, copy, route, metadata[id]);
            if (returnFrame == null && copy.Music.Routes.Any(r => r.SourceId == id && r.SourceDurationMs == route.SourceDurationMs) &&
                copy.Sources.Any(s => s.SourceId == id &&
                    s.InMemorySize == baseline.Sources.Single(b => b.SourceId == id).InMemorySize))
            {
                await Add(id, null, []);
                continue;
            }
            var info = metadata[id];
            var audio = new ReplacementMetadata("Vorbis", info.Channels, (int)info.SampleRateHz, info.SampleCount, "Encoded WEM frames");
            var plan = ReplacementSimulator.Preview(baseline, id, null, new(directory, null, audio, null), returnFrame);
            var edits = BankPatchPlan.Create(baseline, plan, false, sizes);
            changes.AddRange(edits);
            await Add(id, null, edits, edits.Length == 0 ? null : returnFrame);
        }
        await using var modified = File.OpenRead(bank);
        var expected = Ordered(changes);
        await SoundBankWriter.VerifyBytesAsync(originalFile, modified, expected, token);
        BankPatchPlan.VerifyParsed(baseline, copy, expected);
    }

    private static BankEdit[] Ordered(IEnumerable<BankEdit> edits)
    {
        var sorted = edits.OrderBy(e => e.Offset).ToArray();
        for (int i = 1; i < sorted.Length; i++)
            if (sorted[i].Offset < sorted[i - 1].Offset + sorted[i - 1].Width)
                throw new InvalidDataException("Conflicting bank fields cannot be combined safely.");
        return sorted;
    }

    public async Task<PackagedFile[]> WriteAsync(string destination, IReadOnlyDictionary<uint, string> choices,
        CancellationToken token = default, PakOverwrite? overwrite = null, ModMetadata? metadata = null)
    {
        string output = Path.GetFullPath(destination);
        OmegaStrikersPackage.CheckDestination(output, work.FullName, overwrite);
        if (sources.Any(s => output.Equals(s.Option.Package, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose a different name. The output cannot replace an input Pak.");
        var selected = new List<Source>();
        foreach (var group in sources.GroupBy(s => s.Option.Id).OrderBy(g => g.Key))
        {
            if (choices.TryGetValue(group.Key, out string? path))
                selected.Add(group.SingleOrDefault(s => s.Option.Package == path) ??
                    throw new InvalidDataException($"Unknown choice for {group.Key}.wem."));
            else if (group.All(s => s.Option.LinkedId == null) && group.Select(s => (s.Option.Sha256, s.Option.UsesBankEdits, s.Option.ReturnFrame)).Distinct().Count() == 1)
                selected.Add(group.First());
            else throw new InvalidDataException($"Select a source for {group.Key}.wem.");
        }
        foreach (var item in selected)
            if (item.Option.LinkedId is uint partner && !selected.Any(s => s.Option.Id == partner && s.Option.Package == item.Option.Package))
                throw new InvalidDataException($"Keep {item.Option.Id}.wem and {partner}.wem together to preserve paired timing.");

        var edits = Ordered(selected.SelectMany(s => s.Edits));
        string temp = Path.Combine(Path.GetDirectoryName(output)!, $".reprise-{Guid.NewGuid():N}.tmp");
        string bank = Path.Combine(work.FullName, $"{Guid.NewGuid():N}.bnk");
        var inputs = new List<PakV3.Input>();
        bool cleanup = false;
        try
        {
            await using var source = File.OpenRead(original);
            if (Convert.ToHexString(await SHA256.HashDataAsync(source, token)) != referenceHash)
                throw new InvalidDataException("Original bank changed. Reopen the mods.");
            source.Position = 0;
            if (edits.Length != 0)
            {
                await using (var generated = new FileStream(bank, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    await source.CopyToAsync(generated, token);
                    foreach (var edit in edits)
                    {
                        generated.Position = edit.Offset;
                        byte[] bytes = new byte[edit.Width];
                        edit.Encode(bytes, edit.After);
                        await generated.WriteAsync(bytes, token);
                    }
                }
                var verified = File.OpenRead(bank);
                inputs.Add(new("Event/mus.bnk", verified));
                await SoundBankWriter.VerifyBytesAsync(source, verified, edits, token);
                var copy = await SoundBankInspector.InspectAsync(bank, token, includeMusic: true).SingleAsync(token);
                BankPatchPlan.VerifyParsed(baseline, copy, edits);
            }
            foreach (var item in selected)
            {
                var data = File.OpenRead(item.Path);
                inputs.Add(new($"Media/{item.Option.Id}.wem", data));
                if (Convert.ToHexString(await SHA256.HashDataAsync(data, token)) != item.Option.Sha256)
                    throw new InvalidDataException("Temporary media changed. Reopen the mods.");
            }
            PackagedFile[] files;
            await using (var pak = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                cleanup = true;
                files = await PakV3.WriteAsync(pak, OmegaStrikersPackage.Mount, inputs.ToArray(), token, metadata);
                pak.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            OmegaStrikersPackage.Publish(temp, output, overwrite);
            cleanup = false;
            return files;
        }
        finally
        {
            foreach (var input in inputs) input.Data.Dispose();
            if (cleanup) File.Delete(temp);
        }
    }

    public void Dispose() => work.Delete(true);
}

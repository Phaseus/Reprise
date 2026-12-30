using System.Security.Cryptography;

namespace Reprise.Core;

/// <summary>Identifies the specific existing Pak shown in the overwrite prompt.</summary>
public sealed class PakOverwrite
{
    private readonly string path;
    private readonly long size;
    private readonly DateTime modified;

    public PakOverwrite(string package)
    {
        var file = new FileInfo(package);
        path = file.FullName;
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose a regular Pak file in the output folder.");
        size = file.Length;
        modified = file.LastWriteTimeUtc;
        OmegaStrikersPackage.CheckDestination(path, "", this);
    }

    internal void Check(string destination)
    {
        var file = new FileInfo(destination);
        if (file.FullName != path || !file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            file.Length != size || file.LastWriteTimeUtc != modified)
            throw new IOException("The Pak changed since the overwrite prompt. Review the output and try again.");
        SoundBankWriter.CheckOutputDirectory(file.Directory!);
    }
}

public sealed record PackageReport(string OutputPath, string Sha256, long Size, string OriginalBankSha256,
    uint SourceId, uint? IntroId, bool RepeatFullSong, double? IntroMs, double MainMs,
    IReadOnlyList<PackagedFile> Files, IReadOnlyList<string> Warnings);

/// <summary>Offline Omega Strikers Windows overlay for the verified mus.bnk revision.</summary>
public static class OmegaStrikersPackage
{
    internal const string OriginalSha256 = "E9B18FC6D15173AFEF6859190C460BCF95C6C75C1A6E4E7097C6C20CEE101A01";
    internal const string Mount = "../../../OmegaStrikers/Content/WwiseAudio/";

    /// <summary>Checks the index and optional details without extracting or decoding audio.</summary>
    public static ModMetadata? ReadMetadata(string path)
    {
        using var pak = File.OpenRead(path);
        ModMetadata? metadata = null;
        PakV3.ReadMusicIndex(pak, null, value => metadata = value);
        return metadata;
    }

    /// <summary>Lists indexed paths relative to WwiseAudio without extracting or validating payloads.</summary>
    public static string[] ListFiles(string path)
    {
        using var pak = File.OpenRead(path);
        var (mount, entries, _) = PakV3.ReadMusicIndex(pak, null);
        return entries.Select(entry => mount[Mount.Length..] + entry.Name).ToArray();
    }

    public static (string Folder, string Package) ModPaths(string gameDirectory, string modName,
        bool allowExistingPackage = false)
    {
        string name = GameFolders.OutputName(modName);

        string folder = Path.Combine(gameDirectory, name);
        string package = Path.Combine(gameDirectory, $"OmegaStrikers-Windows_{name}_P.pak");
        if (allowExistingPackage && File.Exists(package)) return (folder, package);
        if (Path.Exists(folder) || Path.Exists(package))
            throw new IOException("A mod with this name already exists. Choose a different name.");
        return (folder, package);
    }

    public static Task<PackageReport> CreateAsync(string conversionDirectory, string originalBank,
        string outputPath, CancellationToken token = default, ConversionReport? conversion = null) =>
        CreateAsync(conversionDirectory, originalBank, outputPath, OriginalSha256, token, conversion);

    internal static async Task<PackageReport> CreateAsync(string conversionDirectory, string originalBank,
        string outputPath, string referenceHash, CancellationToken token, ConversionReport? conversion = null,
        ModMetadata? metadata = null)
    {
        token.ThrowIfCancellationRequested();
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(conversionDirectory));
        string output = Path.GetFullPath(outputPath);
        CheckDestination(output, directory);
        string[] paths = Directory.EnumerateFileSystemEntries(directory).Take(4).ToArray();
        if (paths.Length is < 2 or > 3 || paths.Any(p =>
            (File.GetAttributes(p) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
            throw new InvalidDataException("Choose a Phase 6 folder containing only mus.bnk and one or two WEM files.");
        string bankPath = Path.Combine(directory, "mus.bnk");
        if (!paths.Contains(bankPath, StringComparer.Ordinal))
            throw new InvalidDataException("The Omega Strikers conversion folder must contain mus.bnk.");
        var media = paths.Where(p => p != bankPath).Order(StringComparer.Ordinal).ToArray();
        foreach (string path in media)
            if (WemInspector.NumericId(path) is not uint id || id == 0 || Path.GetFileName(path) != $"{id}.wem")
                throw new InvalidDataException($"Expected a numeric WEM filename. Found {Path.GetFileName(path)}.");

        await using var original = File.OpenRead(originalBank);
        string sha = Convert.ToHexString(await SHA256.HashDataAsync(original, token));
        if (sha != referenceHash)
            throw new InvalidDataException("Original bank does not match the supported Omega Strikers mus.bnk revision.");

        await using var bank = File.OpenRead(bankPath);
        await using var first = File.OpenRead(media[0]);
        await using var second = media.Length == 2 ? File.OpenRead(media[1]) : null;
        var inputs = new List<PakV3.Input>
        {
            new("Event/mus.bnk", bank),
            new($"Media/{Path.GetFileName(media[0])}", first)
        };
        if (second != null)
            inputs.Add(new($"Media/{Path.GetFileName(media[1])}", second));

        var (plan, full) = await ValidateSetAsync(original, bank, directory, media, token, conversion);
        string temp = Path.Combine(Path.GetDirectoryName(output)!, $".reprise-{Guid.NewGuid():N}.tmp");
        bool cleanup = false;
        try
        {
            PackageReport report;
            await using (var pak = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                cleanup = true;
                var files = await PakV3.WriteAsync(pak, Mount, inputs.ToArray(), token, metadata);
                pak.Flush(flushToDisk: true);
                pak.Position = 0;
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(pak, token));
                report = new(output, hash, pak.Length, sha, plan.Main!.SourceId, plan.Intro?.SourceId,
                    full, plan.Intro?.ReplacementDurationMs, plan.Main.ReplacementDurationMs, files,
                    ["Experimental package. Game loading, BKHD hash handling and playback are unverified.",
                     "Use only one music package at a time. Other mods can override the same bank or media."]);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: false);
            cleanup = false;
            return report;
        }
        finally
        {
            if (cleanup)
                File.Delete(temp);
        }
    }

    internal static void Publish(string staged, string output, PakOverwrite? overwrite)
    {
        if (overwrite == null) File.Move(staged, output, false);
        else
        {
            overwrite.Check(output);
            File.Replace(staged, output, null);
        }
    }

    internal static void CheckDestination(string path, string directory, PakOverwrite? overwrite = null)
    {
        if (!Path.GetExtension(path).Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':'))
            throw new ArgumentException("Choose a new .pak file outside the game installation.");
        if (overwrite == null) SoundBankWriter.CheckNewDestination(path);
        else overwrite.Check(path);
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            if (parent.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase) ||
                parent.FullName.Equals(directory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose an output outside the Paks and conversion directories.");
    }

    private static async Task<(SimulationReport Plan, bool Full)> ValidateSetAsync(FileStream original,
        FileStream bank, string directory, string[] paths, CancellationToken token, ConversionReport? conversion)
    {
        var baseline = await SoundBankInspector.InspectAsync(original.Name, token, includeMusic: true).SingleAsync(token);
        if (baseline.HasErrors || baseline.Music == null)
            throw new InvalidDataException("The original music bank cannot be inspected.");
        baseline.MediaAnalysis = MediaInspector.MatchBankOnly(baseline, token);
        var copy = await MediaInspector.InspectAsync(bank.Name, directory, token).SingleAsync(token);
        if (copy.HasErrors || copy.MediaAnalysis == null || copy.Music == null)
            throw new InvalidDataException("The converted bank or media failed inspection. Run inspect --media for details.");

        var sizes = new Dictionary<uint, uint>();
        var metadata = new Dictionary<uint, WemMetadata>();
        foreach (string path in paths)
        {
            uint id = WemInspector.NumericId(path)!.Value;
            var file = WemInspector.InspectFile(path, token);
            if (file.Metadata is not { FormatTag: 0xFFFF, Loop: null, Channels: 1 or 2,
                    SampleRateHz: >= 8000 and <= 192000 } info || file.Size is not (> 0 and <= uint.MaxValue) ||
                copy.MediaAnalysis.Comparisons.Count(c => c.SourceId == id && c.Status == MediaStatus.Matched) != 1)
                throw new InvalidDataException($"Source {id} needs one matching Vorbis WEM without a sample loop.");
            metadata.Add(id, info);
            sizes.Add(id, (uint)file.Size.Value);
        }

        // Reconstruct the original conversion from the encoded frames, never from user-supplied offsets.
        uint main = metadata.Keys.First();
        uint? intro = null;
        bool full = false;
        if (metadata.Count == 2)
        {
            var routes = baseline.Music.Routes.Where(r => metadata.ContainsKey(r.SourceId)).ToArray();
            if (routes.Length != 2 || routes[0].SourceId == routes[1].SourceId ||
                routes[0].Steps is not [_, var step])
                throw new InvalidDataException("Expected a unique pair of playlist routes.");
            var playlist = baseline.Music.Nodes.Single(n => n.Id == step.ContainerId);
            if (playlist.Playlist is not [_, var opening, _])
                throw new InvalidDataException("Unrecognized original playlist.");
            int first = routes[0].SegmentId == opening.SegmentId ? 0 : 1;
            intro = routes[first].SourceId;
            main = routes[1 - first].SourceId;
            var changed = copy.Music.Nodes.Where(n => n.Id == playlist.Id).ToArray();
            if (changed.Length != 1 || changed[0].Playlist is not [var group, _, _])
                throw new InvalidDataException("Missing or ambiguous converted playlist.");
            full = group.Loop == 0;
        }
        var format = metadata[main];
        if (metadata.Values.Any(m => m.Channels != format.Channels || m.SampleRateHz != format.SampleRateHz))
            throw new InvalidDataException("The two parts use different audio formats.");
        var combined = new ReplacementMetadata("Vorbis", format.Channels, (int)format.SampleRateHz,
            metadata.Values.Sum(m => m.SampleCount), "Encoded WEM frames");
        if (conversion != null && (conversion.Bank.SourceId != main || conversion.Bank.IntroId != intro ||
            conversion.Bank.RepeatFullSong != full || conversion.Pcm.SampleCount != combined.SampleCount ||
            conversion.Pcm.SampleRateHz != combined.SampleRateHz))
            throw new InvalidDataException("The package timing does not match the conversion.");
        var plan = ReplacementSimulator.Preview(baseline, main, intro, new(directory, null, combined, null),
            conversion?.Bank.SplitSample ?? conversion?.Bank.SingleFileReturnFrame);
        if (intro is uint idIntro && plan.Sequence?.SplitSample != metadata[idIntro].SampleCount)
            throw new InvalidDataException("The intro length does not match the expected split.");
        var edits = BankPatchPlan.Create(baseline, plan, full, sizes);
        await SoundBankWriter.VerifyBytesAsync(original, bank, edits, token);
        BankPatchPlan.VerifyParsed(baseline, copy, edits);
        return (plan, full);
    }
}

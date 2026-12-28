using System.Security.Cryptography;

namespace Reprise.Core;

/// <summary>Omit OutputPath for a dry run. RepeatFullSong only applies to validated intro/theme pairs.</summary>
public sealed record BankPatchRequest(string BankPath, uint SourceId, string ReplacementPath,
    string? OutputPath = null, uint? IntroId = null, bool RepeatFullSong = false, string? MediaRoot = null);

public sealed record BankPatchReport(string BankPath, string? OutputPath, uint BankId, uint Version,
    uint SourceId, uint? IntroId, string ReplacementPath, long? SplitSample, bool RepeatFullSong,
    long FileSize, int ChangedBytes, string SourceSha256, string ExpectedSha256,
    IReadOnlyList<BankEdit> Edits, IReadOnlyList<string> Warnings)
{
    public long? SingleFileReturnFrame { get; init; }
    public bool DryRun => OutputPath == null;
}

/// <summary>Experimental fixed-width v145 timing writer. Never overwrites a file or emits audio.</summary>
public static class SoundBankWriter
{
    public static async Task<BankPatchReport> PatchAsync(BankPatchRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string bankPath = Path.GetFullPath(request.BankPath);
        string audioPath = Path.GetFullPath(request.ReplacementPath);
        string? output = request.OutputPath == null ? null : Path.GetFullPath(request.OutputPath);
        if (request.SourceId == 0 || request.IntroId == 0 || request.IntroId == request.SourceId ||
            (request.RepeatFullSong && request.IntroId == null))
            throw new ArgumentException("Supply distinct nonzero IDs. Full-song looping requires an intro ID.");
        if (Directory.Exists(bankPath) || Directory.Exists(audioPath))
            throw new ArgumentException("Select one bank and one replacement audio file.");
        if (output != null)
            CheckDestination(output, bankPath, audioPath);

        // Keep both inputs read-locked across planning, writing and validation on Windows.
        await using var source = new FileStream(bankPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var audioLock = new FileStream(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var (bank, audio) = await ReadInputsAsync(bankPath, audioPath, request.MediaRoot, cancellationToken);
        return await WriteAsync(request, source, bank, audio, output, null, cancellationToken);
    }

    internal static async Task<(BankReport, ReplacementReport)> ReadInputsAsync(string bankPath,
        string audioPath, string? mediaRoot, CancellationToken cancellationToken)
    {
        var bank = await MediaInspector.InspectAsync(bankPath, mediaRoot, cancellationToken)
            .SingleAsync(cancellationToken);
        if (bank.HasErrors)
            throw new InvalidDataException(bank.Diagnostics.First(d => d.Severity == Severity.Error).Message);
        var audio = await Task.Run(() => ReplacementAudioInspector.InspectFile(audioPath, cancellationToken),
            cancellationToken);
        if (audio.HasErrors)
            throw new InvalidDataException($"Replacement audio: {audio.Diagnostic!.Message}");
        return (bank, audio);
    }

    internal static async Task<BankPatchReport> WriteAsync(BankPatchRequest request, FileStream source,
        BankReport bank, ReplacementReport audio, string? output, IReadOnlyDictionary<uint, uint>? encodedSizes,
        CancellationToken cancellationToken, long? customSplit = null)
    {
        var preview = ReplacementSimulator.Preview(bank, request.SourceId, request.IntroId, audio, customSplit);
        var edits = BankPatchPlan.Create(bank, preview, request.RepeatFullSong, encodedSizes);
        var warnings = bank.Diagnostics.Select(d => d.Message).Concat(preview.Warnings).ToList();
        warnings.Add(encodedSizes == null
            ? "Experimental bank only. Audio, media byte sizes and BKHD hash are unchanged. In-game behavior is unverified."
            : "Experimental conversion. BKHD hash is unchanged. Packaging and in-game behavior are unverified.");

        string? temporary = null;
        try
        {
            FileStream? staging = null;
            if (output != null)
            {
                string candidate = Path.Combine(Path.GetDirectoryName(output)!, $".reprise-{Guid.NewGuid():N}.tmp");
                staging = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    65536, FileOptions.Asynchronous);
                temporary = candidate;
            }
            BankPatchReport report;
            await using (staging)
            {
                if (staging != null)
                {
                    await source.CopyToAsync(staging, cancellationToken);
                    foreach (var edit in edits)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        byte[] bytes = new byte[edit.Width];
                        edit.Encode(bytes, edit.After);
                        staging.Position = edit.Offset;
                        await staging.WriteAsync(bytes, cancellationToken);
                    }
                    await staging.FlushAsync(cancellationToken);
                    staging.Flush(flushToDisk: true);
                }

                var check = await VerifyBytesAsync(source, staging, edits, cancellationToken);
                if (staging != null)
                {
                    staging.Position = 0;
                    var copy = new BankReport(temporary!) { FileSize = staging.Length };
                    using var reader = new BinaryReader(staging, System.Text.Encoding.UTF8, leaveOpen: true);
                    new BankParser(reader, copy, cancellationToken).Parse(includeMusic: true);
                    BankPatchPlan.VerifyParsed(bank, copy, edits);
                }

                report = new BankPatchReport(bank.Path, output, bank.BankId!.Value, bank.Version!.Value,
                    request.SourceId, request.IntroId, audio.Path, preview.Sequence?.SplitSample, request.RepeatFullSong,
                    source.Length, check.Changed, check.Original, check.Expected, edits, warnings)
                { SingleFileReturnFrame = request.IntroId == null ? customSplit : null };
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (temporary != null)
            {
                File.Move(temporary, output!, overwrite: false);
                temporary = null;
            }
            return report;
        }
        finally
        {
            if (temporary != null)
                File.Delete(temporary);
        }
    }

    private static void CheckDestination(string path, string bank, string audio)
    {
        if (path.Equals(bank, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(audio, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Output must differ from both source files.");
        if (!Path.GetExtension(path).Equals(".bnk", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':'))
            throw new ArgumentException("Choose a new .bnk output filename.");
        CheckNewDestination(path);
    }

    internal static void CheckNewDestination(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException($"Output already exists. Choose a new path: {path}");
        if (IsSourceDirectory(Path.GetFileName(path)))
            throw new IOException($"Choose an output outside source folders: {path}");
        var parent = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (!parent.Exists)
            throw new DirectoryNotFoundException($"Create the output directory first: {parent.FullName}");
        CheckOutputDirectory(parent);
    }

    internal static void CheckOutputDirectory(DirectoryInfo parent)
    {
        for (var folder = parent; folder != null; folder = folder.Parent)
        {
            if (IsSourceDirectory(folder.Name) || folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Choose an output outside source folders and directory links: {folder.FullName}");
        }
    }

    private static bool IsSourceDirectory(string name) =>
        name.Equals("Original", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Extracted", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ReplacementAudio", StringComparison.OrdinalIgnoreCase);

    // Rebuild the expected bytes independently from the original. Carry an edit across buffer boundaries.
    internal static async Task<(int Changed, string Original, string Expected)> VerifyBytesAsync(
        Stream source, Stream? copy, IReadOnlyList<BankEdit> edits, CancellationToken token)
    {
        if (copy != null)
        {
            if (copy.Length != source.Length)
                throw new InvalidDataException("Generated bank length changed.");
            copy.Position = 0;
        }
        source.Position = 0;
        using var original = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const int bufferSize = 65536;
        byte[] block = new byte[bufferSize];
        byte[] actual = new byte[bufferSize];
        byte[] before = new byte[sizeof(double)];
        byte[] after = new byte[sizeof(double)];
        int changed = 0;
        while (source.Position < source.Length)
        {
            token.ThrowIfCancellationRequested();
            long start = source.Position;
            int length = (int)Math.Min(bufferSize, source.Length - start);
            await source.ReadExactlyAsync(block.AsMemory(0, length), token);
            original.AppendData(block, 0, length);
            foreach (var edit in edits)
            {
                long from = Math.Max(start, edit.Offset);
                long to = Math.Min(start + length, edit.Offset + edit.Width);
                if (from >= to)
                    continue;
                edit.Encode(before, edit.Before);
                edit.Encode(after, edit.After);
                for (long position = from; position < to; position++)
                {
                    int index = (int)(position - edit.Offset);
                    if (block[position - start] != before[index])
                        throw new InvalidDataException($"Unexpected original {edit.Field} at byte {position}.");
                    if (before[index] != after[index])
                        changed++;
                    block[position - start] = after[index];
                }
            }
            expected.AppendData(block, 0, length);
            if (copy == null)
                continue;
            await copy.ReadExactlyAsync(actual.AsMemory(0, length), token);
            if (!block.AsSpan(0, length).SequenceEqual(actual.AsSpan(0, length)))
                throw new InvalidDataException($"Generated bytes differ from the plan in the block at byte {start}.");
        }
        return (changed, Convert.ToHexString(original.GetHashAndReset()), Convert.ToHexString(expected.GetHashAndReset()));
    }
}

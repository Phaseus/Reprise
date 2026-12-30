using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Reprise.Core;

/// <summary>Selection zero is the game preset. Other indices address the one-based list of custom loops.</summary>
public sealed record SongEdit(uint Id, uint? IntroId, string AudioPath, int Selection, LoopRegion[] Loops,
    bool RepeatFull, AudioFades Fades)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OriginalIntroPath { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public VolumeMatch? VolumeMatch { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackTitle { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public LoopRegion? Selected => Selection == 0 ? null : Loops[Selection - 1];

    internal void Validate()
    {
        if (Id == 0 || IntroId == 0 || IntroId == Id || Loops == null || Loops.Length > 1024 ||
            Selection < 0 || Selection > Loops.Length)
            throw new InvalidDataException($"Invalid source or loop selection for {Id}.");
        Fades.Validate();
        if (TrackTitle != null && !Tracklist.IsTitle(TrackTitle))
            throw new InvalidDataException("Use a track title without a file path or line breaks.");
        VolumeMatch?.Validate();
        foreach (var region in Loops)
            if (region == null || region.Name == null || region.Name.Length > 100 ||
                region.Start < 0 || region.Start >= region.End || !Enum.IsDefined(region.Mode) ||
                region.CrossfadeMs is < 0 or > LoopRegion.MaxCrossfadeMs)
                throw new InvalidDataException($"Invalid loop on {Id}.");
    }
}

/// <summary>Private project file with a bounded JSON index and unencoded source files. Never stores local paths.</summary>
public static class ModProject
{
    private const int MaxIndex = 4 * 1024 * 1024;
    private const long MaxSource = 1024L * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "REPRISE1"u8;
    private sealed record Entry(SongEdit Edit, long Size, string Sha256);
    private sealed record Manifest(string BankHash, string PakHash, Entry[] Entries,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        ModMetadata? Metadata = null);

    public static string CompanionPath(string package) =>
        Path.Combine(GameFolders.Projects(Path.GetDirectoryName(Path.GetFullPath(package))!),
            Path.ChangeExtension(Path.GetFileName(package), ".reprise"));

    public static string? ExistingProject(string gameOutput, string name)
    {
        string file = GameFolders.OutputName(name) + ".reprise";
        string current = Path.Combine(GameFolders.Projects(gameOutput), file);
        string legacy = Path.Combine(gameOutput, file);
        return File.Exists(current) ? current : File.Exists(legacy) ? legacy : null;
    }

    public static string NewPath(string gameOutput, string name)
    {
        string stem = GameFolders.OutputName(name);
        string path = Path.Combine(GameFolders.Projects(gameOutput), stem + ".reprise");
        if (Path.Exists(path) || Path.Exists(Path.Combine(gameOutput, stem + ".reprise")))
            throw new IOException("A project with this name exists. Choose another name.");
        return path;
    }

    /// <summary>Save editable sources independently of a Pak. An empty Pak hash cannot match any package.</summary>
    public static Task<string> SaveAsync(ModSettings settings, IReadOnlyList<SongEdit> edits, string gameOutput,
        string name, CancellationToken token) =>
        SaveAsync(settings, edits, gameOutput, name, token, OmegaStrikersPackage.OriginalSha256);

    internal static Task<string> SaveAsync(ModSettings settings, IReadOnlyList<SongEdit> edits, string gameOutput,
        string name, CancellationToken token, string referenceHash)
    {
        token.ThrowIfCancellationRequested();
        return SaveToAsync(settings, edits, NewPath(Path.GetFullPath(gameOutput), name), false, token, referenceHash);
    }

    public static Task<string> ReplaceAsync(ModSettings settings, IReadOnlyList<SongEdit> edits, string path,
        CancellationToken token) => SaveToAsync(settings, edits, path, true, token, OmegaStrikersPackage.OriginalSha256);

    internal static async Task<string> SaveToAsync(ModSettings settings, IReadOnlyList<SongEdit> edits,
        string path, bool replace, CancellationToken token, string referenceHash)
    {
        token.ThrowIfCancellationRequested();
        ValidateSet(edits);
        path = Path.GetFullPath(path);
        if (!path.EndsWith(".reprise", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a .reprise project file.");
        if (await HashAsync(settings.Bank, token) != referenceHash)
            throw new InvalidDataException("Choose the supported original mus.bnk.");
        string directory = Path.GetDirectoryName(path)!;
        var original = new FileInfo(path);
        GameFolders.CreateOutputDirectory(directory);
        if (replace)
        {
            if (!original.Exists || (original.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The project is missing or is a file link. Use Save as with a different name.");
            if (edits.Any(e => Path.GetFullPath(e.AudioPath).Equals(path, StringComparison.OrdinalIgnoreCase) ||
                e.OriginalIntroPath != null && Path.GetFullPath(e.OriginalIntroPath).Equals(path, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose a project file separate from the source audio.");
            await ReadAsync(path, referenceHash, null, null, token);
        }
        else SoundBankWriter.CheckNewDestination(path);
        var work = Directory.CreateDirectory(Path.Combine(directory, $".reprise-{Guid.NewGuid():N}.tmp"));
        try
        {
            var sources = new List<SongEdit>();
            foreach (var edit in edits)
            {
                token.ThrowIfCancellationRequested();
                var source = await ModBatch.SnapshotAsync(settings, edit, Path.Combine(work.FullName, edit.Id.ToString()), token);
                var clip = await PreviewAudio.LoadAsync(source.AudioPath, settings.Ffmpeg, settings.Vgmstream, token);
                foreach (var loop in edit.Loops) loop.Validate(clip.Frames);
                sources.Add(source);
            }
            string staged = Path.Combine(work.FullName, "draft.reprise");
            await WriteAsync(staged, referenceHash, "", sources, token, settings.Metadata);
            await ReadAsync(staged, referenceHash, "", null, token);
            token.ThrowIfCancellationRequested();
            if (replace)
            {
                var current = new FileInfo(path);
                if (!current.Exists || current.LastWriteTimeUtc != original.LastWriteTimeUtc ||
                    current.Length != original.Length || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The project changed during saving. Use Save as to keep both versions.");
                File.Replace(staged, path, null);
            }
            else File.Move(staged, path, false);
            return path;
        }
        finally { work.Delete(true); }
    }

    public static void ValidateSet(IReadOnlyList<SongEdit> edits)
    {
        if (edits.Count is < 1 or > 64) throw new InvalidDataException("Choose 1–64 songs.");
        var seen = new HashSet<uint>();
        foreach (var edit in edits)
        {
            edit.Validate();
            if (!seen.Add(edit.Id) || edit.IntroId is uint intro && !seen.Add(intro))
                throw new InvalidDataException($"Overlapping media on {edit.Id}. Select the set or its individual tracks only.");
        }
    }

    private static string Extension(string value) => value switch
    {
        ".wav" or ".ogg" or ".mp3" => value,
        _ => throw new InvalidDataException("Unsupported project audio format.")
    };

    internal static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    }

    internal static async Task WriteAsync(string path, string bankHash, string pakHash, IReadOnlyList<SongEdit> edits,
        CancellationToken token, ModMetadata? metadata = null)
    {
        metadata?.Validate();
        ValidateSet(edits);
        var entries = new List<Entry>();
        foreach (var edit in edits)
        {
            long size = new FileInfo(edit.AudioPath).Length;
            if (size is <= 0 or > MaxSource) throw new InvalidDataException("Each source must fit within 1 GiB.");
            string ext = Extension(Path.GetExtension(edit.AudioPath).ToLowerInvariant());
            entries.Add(new(edit with { AudioPath = ext }, size, await HashAsync(edit.AudioPath, token)));
        }
        byte[] index = JsonSerializer.SerializeToUtf8Bytes(new Manifest(bankHash, pakHash, entries.ToArray(), metadata));
        if (index.Length > MaxIndex) throw new InvalidDataException("Project contains too many loop edits.");
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(Magic);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, index.Length);
        output.Write(length);
        output.Write(SHA256.HashData(index));
        output.Write(index);
        foreach (var edit in edits)
        {
            await using var file = File.OpenRead(edit.AudioPath);
            await file.CopyToAsync(output, token);
        }
        output.Flush(true);
    }

    public static async Task<ModMetadata?> ReadMetadataAsync(string path, CancellationToken token = default)
    {
        await using var input = File.OpenRead(path);
        return (await ReadIndexAsync(input, token)).Metadata;
    }

    /// <summary>Lists target media from the saved index without extracting or decoding the sources.</summary>
    public static async Task<uint[]> ListMediaAsync(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        var manifest = await ReadIndexAsync(input, token);
        var ids = new List<uint>();
        foreach (var entry in manifest.Entries)
        {
            if (entry.Edit.IntroId is uint intro) ids.Add(intro);
            ids.Add(entry.Edit.Id);
        }
        return ids.ToArray();
    }

    private static async Task<Manifest> ReadIndexAsync(FileStream input, CancellationToken token)
    {
        byte[] header = new byte[44];
        await input.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
        if (!header.AsSpan(0, 8).SequenceEqual(Magic) || length is <= 0 or > MaxIndex || length > input.Length - input.Position)
            throw new InvalidDataException("Invalid or unsupported Reprise project header.");
        byte[] index = new byte[length];
        await input.ReadExactlyAsync(index, token);
        if (!SHA256.HashData(index).AsSpan().SequenceEqual(header.AsSpan(12)))
            throw new InvalidDataException("Project index checksum mismatch.");
        var manifest = JsonSerializer.Deserialize<Manifest>(index, new JsonSerializerOptions
            { MaxDepth = 10, AllowDuplicateProperties = false });
        if (manifest?.Entries is not { Length: > 0 and <= 64 } ||
            manifest.Entries.Any(e => e?.Edit == null || e.Size is <= 0 or > MaxSource) ||
            manifest.Entries.Sum(e => e.Size) != input.Length - input.Position)
            throw new InvalidDataException("Invalid project, truncated audio or incompatible original music bank.");
        manifest.Metadata?.Validate();
        ValidateSet(manifest.Entries.Select(e => e.Edit).ToArray());
        foreach (var entry in manifest.Entries) Extension(entry.Edit.AudioPath);
        return manifest;
    }

    // A null directory verifies a staged project without making a second copy of the sources.
    internal static async Task<SongEdit[]> ReadAsync(string path, string bankHash, string? pakHash, string? directory,
        CancellationToken token, Action<ModMetadata?>? onMetadata = null)
    {
        await using var input = File.OpenRead(path);
        var manifest = await ReadIndexAsync(input, token);
        if (manifest.BankHash != bankHash)
            throw new InvalidDataException("Incompatible original music bank.");
        if (pakHash != null && manifest.PakHash != pakHash)
            throw new InvalidDataException("The saved project failed Pak hash verification.");
        var edits = manifest.Entries.Select(e => e.Edit).ToArray();
        byte[] buffer = new byte[65536];
        for (int i = 0; i < edits.Length; i++)
        {
            var entry = manifest.Entries[i];
            var ext = entry.Edit.AudioPath;
            string? file = directory == null ? null : Path.Combine(directory, $"{entry.Edit.Id}{ext}");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var output = file == null ? null : new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            for (long left = entry.Size; left > 0;)
            {
                int n = (int)Math.Min(buffer.Length, left);
                await input.ReadExactlyAsync(buffer.AsMemory(0, n), token);
                hash.AppendData(buffer, 0, n);
                if (output != null) await output.WriteAsync(buffer.AsMemory(0, n), token);
                left -= n;
            }
            if (Convert.ToHexString(hash.GetHashAndReset()) != entry.Sha256)
                throw new InvalidDataException($"Project audio checksum mismatch for {entry.Edit.Id}.");
            if (file != null) edits[i] = entry.Edit with { AudioPath = file };
        }
        onMetadata?.Invoke(manifest.Metadata);
        return edits;
    }
}

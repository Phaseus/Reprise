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

    [System.Text.Json.Serialization.JsonIgnore]
    public LoopRegion? Selected => Selection == 0 ? null : Loops[Selection - 1];

    internal void Validate()
    {
        if (Id == 0 || IntroId == 0 || IntroId == Id || Loops == null || Loops.Length > 1024 ||
            Selection < 0 || Selection > Loops.Length)
            throw new InvalidDataException($"Invalid source or loop selection for {Id}.");
        Fades.Validate();
        foreach (var region in Loops)
            if (region == null || region.Name == null || region.Name.Length > 100 ||
                region.Start < 0 || region.Start >= region.End || !Enum.IsDefined(region.Mode))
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
    private sealed record Manifest(string BankHash, string PakHash, Entry[] Entries);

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
        CancellationToken token)
    {
        ValidateSet(edits);
        var entries = new List<Entry>();
        foreach (var edit in edits)
        {
            long size = new FileInfo(edit.AudioPath).Length;
            if (size is <= 0 or > MaxSource) throw new InvalidDataException("Each source must fit within 1 GiB.");
            string ext = Extension(Path.GetExtension(edit.AudioPath).ToLowerInvariant());
            entries.Add(new(edit with { AudioPath = ext }, size, await HashAsync(edit.AudioPath, token)));
        }
        byte[] index = JsonSerializer.SerializeToUtf8Bytes(new Manifest(bankHash, pakHash, entries.ToArray()));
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

    // A null directory verifies a staged project without making a second copy of the sources.
    internal static async Task<SongEdit[]> ReadAsync(string path, string bankHash, string? pakHash, string? directory,
        CancellationToken token)
    {
        await using var input = File.OpenRead(path);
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
        if (manifest?.Entries is not { Length: > 0 and <= 64 } || manifest.BankHash != bankHash ||
            manifest.Entries.Any(e => e?.Edit == null || e.Size is <= 0 or > MaxSource) ||
            manifest.Entries.Sum(e => e.Size) != input.Length - input.Position)
            throw new InvalidDataException("Invalid project, truncated audio or incompatible original music bank.");
        if (pakHash != null && manifest.PakHash != pakHash)
            throw new InvalidDataException("The adjacent project belongs to another Pak. Open the project directly or move the Pak to a separate folder.");
        var edits = manifest.Entries.Select(e => e.Edit).ToArray();
        ValidateSet(edits);
        byte[] buffer = new byte[65536];
        for (int i = 0; i < edits.Length; i++)
        {
            var entry = manifest.Entries[i];
            var ext = Extension(entry.Edit.AudioPath);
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
        return edits;
    }
}

using System.Security.Cryptography;
using System.Text;

namespace Reprise.Core;

public sealed record PackagedFile(string Path, long Size, string Sha256);

/// <summary>Small, uncompressed Unreal Pak v3 overlays. Only writes known paths supplied by the game profile.</summary>
internal static partial class PakV3
{
    private const uint Magic = 0x5A6F12E1;
    private const int Version = 3;
    private const int HeaderSize = 53;
    private const int FooterSize = 44;
    private const int BufferSize = 65536;

    internal sealed record Input(string Name, Stream Data);
    private sealed record Entry(Input Input, long Offset, byte[] Digest, PackagedFile File);

    internal static async Task<PackagedFile[]> WriteAsync(Stream pak, string mount, Input[] inputs, CancellationToken token,
        ModMetadata? metadata = null)
    {
        if (pak.Length != 0 || pak.Position != 0 || inputs.Length is < 1 or > MaxEntries ||
            inputs.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Length)
            throw new InvalidDataException("Expected a new archive and distinct entries within the music archive limit.");
        if (!mount.StartsWith("../../../", StringComparison.Ordinal) || !mount.EndsWith('/') ||
            !SafeRelativePath(mount[9..^1]) || inputs.Any(i => !SafeRelativePath(i.Name) || i.Data.Length == 0))
            throw new InvalidDataException("Unsafe package path or empty input.");

        using var details = new MemoryStream();
        if (metadata != null)
        {
            metadata.Validate();
            System.Text.Json.JsonSerializer.Serialize(details, metadata);
            var name = ModMetadata.EntryName(details.ToArray());
            if (details.Length > ModMetadata.MaxBytes || inputs.Any(i => i.Name.StartsWith("Reprise/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Invalid or duplicate mod details.");
            inputs = [.. inputs, new Input(name, details)];
        }
        var entries = new List<Entry>();
        using var writer = new BinaryWriter(pak, Encoding.ASCII, leaveOpen: true);
        foreach (var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            long offset = pak.Position;
            pak.Position += HeaderSize;
            // SHA-1 is the UE v3 on-disk checksum. Reports use SHA-256.
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            input.Data.Position = 0;
            byte[] buffer = new byte[BufferSize];
            int count;
            while ((count = await input.Data.ReadAsync(buffer, token)) != 0)
            {
                sha1.AppendData(buffer, 0, count);
                sha256.AppendData(buffer, 0, count);
                await pak.WriteAsync(buffer.AsMemory(0, count), token);
            }
            var file = new PackagedFile(mount + input.Name, input.Data.Length,
                Convert.ToHexString(sha256.GetHashAndReset()));
            var entry = new Entry(input, offset, sha1.GetHashAndReset(), file);
            entries.Add(entry);
            long end = pak.Position;
            pak.Position = offset;
            WriteHeader(writer, entry, 0); // Local header offsets are zero. Index offsets are absolute.
            pak.Position = end;
        }

        long indexStart = pak.Position;
        using var index = new MemoryStream();
        using (var records = new BinaryWriter(index, Encoding.ASCII, leaveOpen: true))
        {
            WriteString(records, mount);
            records.Write(entries.Count);
            foreach (var entry in entries)
            {
                WriteString(records, entry.Input.Name);
                WriteHeader(records, entry, entry.Offset);
            }
        }
        byte[] bytes = index.ToArray();
        writer.Write(bytes);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(indexStart);
        writer.Write(index.Length);
        writer.Write(SHA1.HashData(bytes));
        await pak.FlushAsync(token);
        await VerifyAsync(pak, mount, inputs, token);
        return entries.Select(e => e.File).ToArray();
    }

    private static bool SafeRelativePath(string path) =>
        path.Length is > 0 and <= 256 &&
        path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-') &&
        path.Split('/').All(p => p is not ("" or "." or ".."));

    private static void WriteString(BinaryWriter writer, string name)
    {
        writer.Write(name.Length + 1); // Positive FString count includes the ASCII terminator.
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
    }

    private static void WriteHeader(BinaryWriter writer, Entry entry, long offset)
    {
        writer.Write(offset);
        writer.Write(entry.File.Size);
        writer.Write(entry.File.Size);
        writer.Write(0); // No compression
        writer.Write(entry.Digest);
        writer.Write((byte)0); // No flags
        writer.Write(0); // No compression blocks
    }

    // Compare to trusted input dimensions before following any serialized range.
    internal static async Task VerifyAsync(Stream pak, string mount, Input[] inputs, CancellationToken token)
    {
        using var reader = new BinaryReader(pak, Encoding.ASCII, leaveOpen: true);
        long indexStart = inputs.Sum(i => HeaderSize + i.Data.Length);
        int indexSize = 4 + mount.Length + 1 + 4 + inputs.Sum(i => 4 + i.Name.Length + 1 + HeaderSize);
        if (pak.Length != indexStart + indexSize + FooterSize)
            throw new InvalidDataException("Unexpected package length.");
        pak.Position = indexStart + indexSize;
        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version || reader.ReadInt64() != indexStart ||
            reader.ReadInt64() != indexSize)
            throw new InvalidDataException("Invalid v3 package footer or index range.");
        byte[] digest = reader.ReadBytes(20);
        pak.Position = indexStart;
        if (!SHA1.HashData(reader.ReadBytes(indexSize)).AsSpan().SequenceEqual(digest))
            throw new InvalidDataException("Package index checksum mismatch.");
        pak.Position = indexStart;
        RequireString(reader, mount);
        if (reader.ReadInt32() != inputs.Length)
            throw new InvalidDataException("Package entry count mismatch.");

        long offset = 0;
        byte[] actual = new byte[BufferSize], expected = new byte[BufferSize];
        foreach (var input in inputs)
        {
            RequireString(reader, input.Name);
            byte[] indexed = ReadHeader(reader, offset, input);
            long resume = pak.Position;
            pak.Position = offset;
            byte[] local = ReadHeader(reader, 0, input);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            input.Data.Position = 0;
            while (input.Data.Position < input.Data.Length)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(BufferSize, input.Data.Length - input.Data.Position);
                await input.Data.ReadExactlyAsync(expected.AsMemory(0, count), token);
                await pak.ReadExactlyAsync(actual.AsMemory(0, count), token);
                if (!expected.AsSpan(0, count).SequenceEqual(actual.AsSpan(0, count)))
                    throw new InvalidDataException($"Package data mismatch for {input.Name} at {pak.Position - count}.");
                hash.AppendData(actual, 0, count);
            }
            if (!local.AsSpan().SequenceEqual(indexed) || !local.AsSpan().SequenceEqual(hash.GetHashAndReset()))
                throw new InvalidDataException($"Package checksum mismatch for {input.Name}.");
            offset = pak.Position;
            pak.Position = resume;
        }
        if (offset != indexStart || pak.Position != indexStart + indexSize)
            throw new InvalidDataException("Package entry boundaries do not match the index.");
    }

    private static void RequireString(BinaryReader reader, string expected)
    {
        if (reader.ReadInt32() != expected.Length + 1 ||
            !reader.ReadBytes(expected.Length).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(expected)) ||
            reader.ReadByte() != 0)
            throw new InvalidDataException($"Expected package path {expected}.");
    }

    private static byte[] ReadHeader(BinaryReader reader, long offset, Input input)
    {
        if (reader.ReadInt64() != offset || reader.ReadInt64() != input.Data.Length ||
            reader.ReadInt64() != input.Data.Length || reader.ReadInt32() != 0)
            throw new InvalidDataException($"Unexpected package header for {input.Name}.");
        byte[] hash = reader.ReadBytes(20);
        if (reader.ReadByte() != 0 || reader.ReadInt32() != 0)
            throw new InvalidDataException($"Unsupported entry flags or block size for {input.Name}.");
        return hash;
    }
}

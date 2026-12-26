using System.Security.Cryptography;
using System.Text;

namespace Reprise.Core;

internal static partial class PakV3
{
    private const int MaxEntries = 257;

    // Restrict extraction to the exact contiguous layout produced by WriteAsync.
    internal static async Task<uint[]> ReadMusicAsync(string path, string directory, long bankLength, CancellationToken token)
    {
        await using var pak = File.OpenRead(path);
        if (pak.Length < FooterSize) throw new InvalidDataException("Truncated Pak footer.");
        pak.Position = pak.Length - FooterSize;
        using var footer = new BinaryReader(pak, Encoding.ASCII, true);
        if (footer.ReadUInt32() != Magic || footer.ReadInt32() != Version)
            throw new InvalidDataException("Expected an uncompressed Unreal Pak v3 music mod.");
        long start = footer.ReadInt64(), size = footer.ReadInt64();
        if (size is <= 0 or > 65536 || start <= 0 || start != pak.Length - FooterSize - size)
            throw new InvalidDataException("Invalid music Pak index range.");
        byte[] digest = footer.ReadBytes(20);
        pak.Position = start;
        byte[] bytes = footer.ReadBytes((int)size);
        if (!SHA1.HashData(bytes).AsSpan().SequenceEqual(digest))
            throw new InvalidDataException("Pak index checksum mismatch.");
        using var index = new BinaryReader(new MemoryStream(bytes));
        RequireString(index, OmegaStrikersPackage.Mount);
        int count = index.ReadInt32();
        if (count is < 2 or > MaxEntries) throw new InvalidDataException("Invalid music Pak entry count.");
        var entries = new List<(string Name, string File, long Length)>();
        var ids = new HashSet<uint>();
        long offset = 0;
        bool bank = false;
        for (int i = 0; i < count; i++)
        {
            int length = index.ReadInt32();
            if (length is < 2 or > 64) throw new InvalidDataException("Invalid Pak path length.");
            string name = Encoding.ASCII.GetString(index.ReadBytes(length - 1));
            if (index.ReadByte() != 0) throw new InvalidDataException("Invalid Pak path terminator.");
            long position = index.ReadInt64(), dataSize = index.ReadInt64();
            if (position != offset || dataSize is <= 0 or > uint.MaxValue || dataSize > start - offset - HeaderSize ||
                index.ReadInt64() != dataSize || index.ReadInt32() != 0)
                throw new InvalidDataException($"Unsupported compression or invalid size at Pak offset {offset}.");
            index.ReadBytes(20);
            if (index.ReadByte() != 0 || index.ReadInt32() != 0)
                throw new InvalidDataException("Unsupported Pak flags.");
            if (name == "Event/mus.bnk" && !bank && dataSize == bankLength)
                bank = true;
            else if (name.Length <= 10 || !uint.TryParse(name.AsSpan(6, name.Length - 10), out uint id) ||
                id == 0 || name != $"Media/{id}.wem" || !ids.Add(id))
                throw new InvalidDataException($"Unexpected, duplicate or incompatible Pak entry: {name}.");
            entries.Add((name, Path.Combine(directory, Path.GetFileName(name)), dataSize));
            offset += HeaderSize + dataSize;
        }
        if (!bank || offset != start || index.BaseStream.Position != size)
            throw new InvalidDataException("Expected one mus.bnk and contiguous numeric WEM entries.");

        var inputs = new List<Input>();
        try
        {
            pak.Position = 0;
            byte[] buffer = new byte[BufferSize];
            foreach (var entry in entries)
            {
                pak.Position += HeaderSize;
                var file = new FileStream(entry.File, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                inputs.Add(new(entry.Name, file));
                for (long remaining = entry.Length; remaining > 0;)
                {
                    int n = (int)Math.Min(remaining, buffer.Length);
                    await pak.ReadExactlyAsync(buffer.AsMemory(0, n), token);
                    await file.WriteAsync(buffer.AsMemory(0, n), token);
                    remaining -= n;
                }
            }
            await VerifyAsync(pak, OmegaStrikersPackage.Mount, inputs.ToArray(), token);
            return ids.ToArray();
        }
        finally
        {
            foreach (var input in inputs) input.Data.Dispose();
        }
    }
}

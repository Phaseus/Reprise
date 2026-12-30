using System.Security.Cryptography;
using System.Text;

namespace Reprise.Core;

internal static partial class PakV3
{
    private const int MaxEntries = 257;

    // Keep the serialized mount and names for verification. Only canonical numeric WEMs
    // and the exact bank path may be staged. Optional details stay in memory.
    internal static (string Mount, List<(string Name, long Length)> Entries, uint[] Ids)
        ReadMusicIndex(FileStream pak, long? bankLength, Action<ModMetadata>? readDetails = null)
    {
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
        const string mediaMount = OmegaStrikersPackage.Mount + "Media/";
        bool mediaRoot = index.ReadInt32() == mediaMount.Length + 1;
        string mount = mediaRoot ? mediaMount : OmegaStrikersPackage.Mount;
        index.BaseStream.Position = 0;
        RequireString(index, mount);
        int count = index.ReadInt32();
        if (count is < 1 or > MaxEntries + 1) throw new InvalidDataException("Invalid music Pak entry count.");
        var entries = new List<(string Name, long Length)>();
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
            var checksum = index.ReadBytes(20);
            if (index.ReadByte() != 0 || index.ReadInt32() != 0)
                throw new InvalidDataException("Unsupported Pak flags.");
            string relative = mediaRoot ? "Media/" + name : name;
            if (!mediaRoot && i == count - 1 && IsDetailsPath(name) && dataSize <= ModMetadata.MaxBytes)
            {
                if (readDetails != null)
                {
                    // Only read the bounded final entry when browsing without extracting audio.
                    pak.Position = offset;
                    byte[] data = new byte[(int)dataSize];
                    using var payload = new MemoryStream(data, writable: false);
                    var local = ReadHeader(footer, 0, new Input(name, payload));
                    pak.ReadExactly(data);
                    if (!checksum.AsSpan().SequenceEqual(local) || !SHA1.HashData(data).AsSpan().SequenceEqual(local))
                        throw new InvalidDataException("Mod details checksum mismatch.");
                    readDetails(ModMetadata.Parse(name, data));
                }
            }
            else if (i >= MaxEntries)
                throw new InvalidDataException("Too many music entries.");
            else if (relative == "Event/mus.bnk" && !bank && (bankLength == null || dataSize == bankLength))
                bank = true;
            else if (relative.Length <= 10 || !uint.TryParse(relative.AsSpan(6, relative.Length - 10), out uint id) ||
                id == 0 || relative != $"Media/{id}.wem" || !ids.Add(id))
                throw new InvalidDataException($"Unexpected, duplicate or incompatible Pak entry: {name}.");
            entries.Add((name, dataSize));
            offset += HeaderSize + dataSize;
        }
        if (ids.Count == 0 || offset != start || index.BaseStream.Position != size)
            throw new InvalidDataException("Expected contiguous numeric WEM entries and at most one mus.bnk.");

        return (mount, entries, ids.ToArray());
    }

    private static bool IsDetailsPath(string name) => name.Length == 45 &&
        name.StartsWith("Reprise/", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal) &&
        !name.AsSpan(8, 32).ContainsAnyExcept("0123456789ABCDEF");

    internal static async Task<uint[]> ReadMusicAsync(string path, string directory, long bankLength, CancellationToken token,
        Action<ModMetadata>? onMetadata = null)
    {
        await using var pak = File.OpenRead(path);
        var (mount, entries, ids) = ReadMusicIndex(pak, bankLength);
        var inputs = new List<Input>();
        try
        {
            pak.Position = 0;
            byte[] buffer = new byte[BufferSize];
            foreach (var entry in entries)
            {
                pak.Position += HeaderSize;
                if (IsDetailsPath(entry.Name))
                {
                    byte[] data = new byte[checked((int)entry.Length)];
                    await pak.ReadExactlyAsync(data, token);
                    inputs.Add(new(entry.Name, new MemoryStream(data, writable: false)));
                    continue;
                }
                var pathInStage = Path.Combine(directory, Path.GetFileName(entry.Name));
                var file = new FileStream(pathInStage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                inputs.Add(new(entry.Name, file));
                for (long remaining = entry.Length; remaining > 0;)
                {
                    int n = (int)Math.Min(remaining, buffer.Length);
                    await pak.ReadExactlyAsync(buffer.AsMemory(0, n), token);
                    await file.WriteAsync(buffer.AsMemory(0, n), token);
                    remaining -= n;
                }
            }
            await VerifyAsync(pak, mount, inputs.ToArray(), token);
            if (inputs[^1].Data is MemoryStream details)
            {
                var metadata = ModMetadata.Parse(inputs[^1].Name, details.ToArray());
                onMetadata?.Invoke(metadata);
            }
            return ids;
        }
        finally
        {
            foreach (var input in inputs) input.Data.Dispose();
        }
    }
}

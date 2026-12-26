using System.Buffers.Binary;
using System.Text;

namespace Reprise.Core;

internal sealed partial class BankParser(BinaryReader reader, BankReport report, CancellationToken token)
{
    private const uint SupportedVersion = 145;
    private const int HeaderSize = 40;
    private const int MaxChunks = 4096;
    private const int MaxRecords = 250_000;
    private const int MaxDiagnostics = 256;
    private int remainingRecords = MaxRecords;
    private long Position => reader.BaseStream.Position;

    public void Parse(bool includeMusic)
    {
        ScanChunks();
        if (report.Chunks.Count == 0 && report.HasErrors)
            return;
        if (report.Chunks.Count == 0 || report.Chunks[0].Tag != "BKHD")
        {
            Error("Expected a leading BKHD chunk.", "BKHD", 0);
            return;
        }

        var header = Unique("BKHD");
        if (header is null)
            return;

        ReadChunk(header, input =>
        {
            uint version = input.UInt32();
            report.Version = version;
            if (version != SupportedVersion)
                throw new InvalidDataException($"Unsupported version {version}. Only little-endian v145 is supported.");
            if (header.Size < HeaderSize)
                throw new InvalidDataException($"Truncated v145 header. Expected at least {HeaderSize} bytes.");
            report.BankId = input.UInt32();
        });
        if (report.BankId is null)
            return;

        var data = Unique("DATA");
        var index = Unique("DIDX");
        if (index != null)
            ReadChunk(index, input => ReadIndex(input, data));
        else if (data != null)
            Warn("Cannot locate individual media without a unique DIDX.", data.Tag, data.Offset);

        if (includeMusic)
            report.Music = new MusicHierarchy();
        if (Unique("HIRC") is { } hierarchy)
            ReadChunk(hierarchy, ReadHierarchy);
        if (report.Music is { } music)
            new MusicResolver(report, music, AddDiagnostic, token).Resolve();
        if (Unique("STID") is { } names)
            ReadChunk(names, ReadNames);
    }

    private void ScanChunks()
    {
        long length = reader.BaseStream.Length;
        Span<byte> tagBytes = stackalloc byte[4];
        while (Position < length)
        {
            token.ThrowIfCancellationRequested();
            long start = Position;
            if (report.Chunks.Count >= MaxChunks)
            {
                Error($"Chunk limit of {MaxChunks} reached.", null, start);
                return;
            }
            if (length - start < 8)
            {
                Error("Truncated chunk header. Expected 8 bytes.", null, start);
                return;
            }

            reader.BaseStream.ReadExactly(tagBytes);
            string tag = tagBytes.ContainsAnyExceptInRange((byte)32, (byte)126)
                ? "0x" + Convert.ToHexString(tagBytes)
                : Encoding.ASCII.GetString(tagBytes);
            uint size = reader.ReadUInt32();
            if (start == 0 && tag == "BKHD" && size >= 4 && length - Position >= 4)
            {
                // Check the byte order before trusting the length of a potentially large bank.
                uint rawVersion = reader.ReadUInt32();
                reader.BaseStream.Position -= 4;
                if (BinaryPrimitives.ReverseEndianness(rawVersion) == SupportedVersion)
                {
                    Error("Unsupported big-endian byte order. Expected little-endian v145.", tag, start);
                    return;
                }
            }
            if (size > length - Position)
            {
                Error($"Chunk declares {size} bytes with only {length - Position} available. Check truncation or byte order (little-endian only).", tag, start);
                return;
            }

            bool supported = tag is "BKHD" or "DIDX" or "DATA" or "HIRC" or "STID";
            bool known = supported || tag is "INIT" or "STMG" or "ENVS" or "PLAT";
            report.Chunks.Add(new(tag, start, size, known));
            if (!supported)
                Warn(known ? "Recognized chunk, payload unsupported." : "Unknown chunk skipped.", tag, start);

            reader.BaseStream.Position += size;
        }
    }

    private BankChunk? Unique(string tag)
    {
        BankChunk? match = null;
        foreach (var chunk in report.Chunks)
        {
            if (chunk.Tag != tag)
                continue;
            if (match != null)
            {
                Error("Duplicate chunk. Skipping ambiguous payloads.", tag, chunk.Offset);
                return null;
            }
            match = chunk;
        }
        return match;
    }

    private void ReadChunk(BankChunk chunk, Action<Region> parse)
    {
        reader.BaseStream.Position = chunk.PayloadOffset;
        try
        {
            parse(new Region(reader, chunk.PayloadOffset + chunk.Size));
        }
        catch (InvalidDataException ex)
        {
            Error(ex.Message, chunk.Tag, Position);
        }
    }

    private void ReadIndex(Region input, BankChunk? data)
    {
        const int entrySize = 12;
        if (input.Remaining % entrySize != 0)
            throw new InvalidDataException("DIDX size must be a multiple of 12 bytes.");
        uint count = (uint)(input.Remaining / entrySize);
        CheckCount(input, count, entrySize, "media");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            uint id = input.UInt32();
            uint start = input.UInt32();
            uint size = input.UInt32();
            long? absolute = null;
            if (data is null)
                Error($"Media {id} has no unique DATA chunk.", "DIDX", offset);
            else if ((long)start + size > data.Size || size == 0)
                Error($"Media {id} has invalid offset {start} or size {size} for DATA size {data.Size}.", "DIDX", offset);
            else
                absolute = data.PayloadOffset + start;
            report.Media.Add(new(id, start, size, absolute));
        }
    }

    private void ReadNames(Region input)
    {
        uint type = input.UInt32();
        if (type != 1)
        {
            Warn($"Unsupported string table type {type}.", "STID", Position - 4);
            return;
        }
        uint count = input.UInt32();
        CheckCount(input, count, 5, "bank name");
        var utf8 = new UTF8Encoding(false, true);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            uint id = input.UInt32();
            byte length = input.Byte();
            input.Require(length);
            try
            {
                report.BankNames.Add(new(id, utf8.GetString(reader.ReadBytes(length))));
            }
            catch (DecoderFallbackException)
            {
                Warn($"Name of bank {id} is not valid UTF-8.", "STID", Position - length);
            }
        }
        CheckTrailing(input, "STID");
    }

    private void CheckCount(Region input, uint count, int minimumSize, string kind)
    {
        if (count > input.Remaining / minimumSize)
            throw new InvalidDataException($"Invalid {kind} count {count} for {input.Remaining} remaining bytes.");
        if (count > remainingRecords)
            throw new InvalidDataException($"Bank exceeds the {MaxRecords} record limit at {kind} count {count}.");
        remainingRecords -= (int)count;
    }

    private void CheckTrailing(Region input, string tag)
    {
        if (input.Remaining != 0)
            Warn($"{input.Remaining} unexpected trailing bytes.", tag, Position);
    }

    private void Warn(string message, string tag, long offset) =>
        AddDiagnostic(new(Severity.Warning, message, tag, offset));

    private void Error(string message, string? tag, long offset) =>
        AddDiagnostic(new(Severity.Error, message, tag, offset));

    private void AddDiagnostic(Diagnostic diagnostic)
    {
        if (report.Diagnostics.Count < MaxDiagnostics)
            report.Diagnostics.Add(diagnostic);
        else if (report.Diagnostics.Count == MaxDiagnostics)
            report.Diagnostics.Add(new(Severity.Error, "Diagnostic limit reached. Further messages omitted.",
                diagnostic.Chunk, diagnostic.Offset));
    }

    // A child region shares the cursor but can never extend beyond its parent.
    private sealed class Region(BinaryReader reader, long end)
    {
        public long Remaining => end - reader.BaseStream.Position;
        public void Require(long bytes)
        {
            if (bytes > Remaining)
                throw new InvalidDataException($"Truncated structure. Need {bytes} bytes, have {Remaining}.");
        }

        public Region Child(uint size)
        {
            Require(size);
            return new Region(reader, reader.BaseStream.Position + size);
        }

        public void SkipRest() => reader.BaseStream.Position = end;
        public byte Byte()
        {
            Require(1);
            return reader.ReadByte();
        }

        public uint UInt32()
        {
            Require(4);
            return reader.ReadUInt32();
        }

        public ushort UInt16()
        {
            Require(2);
            return reader.ReadUInt16();
        }

        public short Int16() => unchecked((short)UInt16());
        public int Int32() => unchecked((int)UInt32());

        public bool Flag() => Byte() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Expected a boolean flag.")
        };

        // Wwise writes high-order 7-bit groups first, unlike BinaryReader.Read7BitEncodedInt.
        public uint VariableUInt()
        {
            uint result = 0;
            for (int i = 0; i < 5; i++)
            {
                byte part = Byte();
                if (result > uint.MaxValue >> 7)
                    break;
                result = (result << 7) | (uint)(part & 0x7F);
                if ((part & 0x80) == 0)
                    return result;
            }
            throw new InvalidDataException("Invalid variable-length unsigned integer.");
        }

        public float Single()
        {
            Require(4);
            float value = reader.ReadSingle();
            if (!float.IsFinite(value))
                throw new InvalidDataException("Non-finite floating-point value.");
            return value;
        }

        public double Milliseconds()
        {
            Require(8);
            double value = reader.ReadDouble();
            if (!double.IsFinite(value))
                throw new InvalidDataException("Non-finite time.");
            return value;
        }
    }
}

using System.Text;

namespace Reprise.Core;

/// <summary>Reads only RIFF framing and selected WAVE metadata. Never reads encoded audio packets.</summary>
internal sealed class WemParser(BinaryReader reader, long end, CancellationToken token)
{
    private const int ChunkLimit = 4096;
    private const ushort Vorbis = 0xFFFF;
    private const ushort Pcm = 1;
    private long Position => reader.BaseStream.Position;
    internal string Chunk { get; private set; } = "RIFF";
    internal long ChunkOffset { get; private set; } = reader.BaseStream.Position;
    private sealed record Part(string Name, long Offset, uint Size);

    internal WemMetadata Parse()
    {
        if (end - Position < 12)
            throw new InvalidDataException("Truncated RIFF header.");
        if (Tag() != "RIFF")
            throw new InvalidDataException("Expected a little-endian RIFF file. RIFX and RF64 are unsupported.");
        uint size = reader.ReadUInt32();
        if (size != end - Position)
            throw new InvalidDataException($"RIFF declares {size} bytes, available {end - Position}.");
        if (Tag() != "WAVE")
            throw new InvalidDataException("Expected WAVE form type.");

        Part? format = null, data = null, sampler = null;
        int chunks = 0;
        while (Position < end)
        {
            token.ThrowIfCancellationRequested();
            ChunkOffset = Position;
            Chunk = "RIFF";
            if (++chunks > ChunkLimit)
                throw new InvalidDataException("RIFF chunk count exceeds inspection limit.");
            if (end - Position < 8)
                throw new InvalidDataException("Truncated RIFF chunk header.");
            Chunk = Tag();
            uint length = reader.ReadUInt32();
            if (length > end - Position)
                throw new InvalidDataException($"Chunk declares {length} bytes, available {end - Position}.");
            var part = new Part(Chunk, Position, length);
            switch (Chunk)
            {
                case "fmt ": format = Unique(format, part); break;
                case "data": data = Unique(data, part); break;
                case "smpl": sampler = Unique(sampler, part); break;
                case "vorb": throw new InvalidDataException("Unsupported legacy Vorbis layout with separate vorb chunk.");
            }

            // WEM uses exact chunk sizes. In particular, odd final data sizes can be unpadded.
            reader.BaseStream.Position += length;
            // wav2wem also emits RIFF word padding after odd final data payloads.
            // Count it in the file size, never in the audio bytes or seek offsets.
            if (Chunk == "data" && (length & 1) != 0 && end - Position == 1 && reader.ReadByte() != 0)
                throw new InvalidDataException("Expected zero padding after odd final WEM data.");
        }

        if (format == null || data == null || data.Size == 0)
        {
            Chunk = "RIFF";
            ChunkOffset = Position;
            throw new InvalidDataException("Expected one fmt chunk and nonempty data.");
        }

        Select(format, 16);
        ushort tag = reader.ReadUInt16();
        ushort channels = reader.ReadUInt16();
        uint rate = reader.ReadUInt32();
        uint byteRate = reader.ReadUInt32();
        ushort alignment = reader.ReadUInt16();
        ushort bits = reader.ReadUInt16();
        if (channels == 0 || rate == 0)
            throw new InvalidDataException("Channel count and sample rate must be positive.");

        string codec;
        long samples;
        switch (tag)
        {
            case Vorbis:
                if (channels > byte.MaxValue)
                    throw new InvalidDataException("Vorbis channel count exceeds the codec limit.");
                if (format.Size != 0x42 || reader.ReadUInt16() != 0x30 || alignment != 0 || bits != 0)
                    throw new InvalidDataException("Unsupported Wwise Vorbis fmt layout.");
                reader.BaseStream.Position = format.Offset + 0x18;
                samples = reader.ReadInt32();
                reader.BaseStream.Position = format.Offset + 0x28;
                uint seekSize = reader.ReadUInt32();
                uint audioStart = reader.ReadUInt32();
                if (samples <= 0 || seekSize >= audioStart || audioStart >= data.Size)
                    throw new InvalidDataException("Invalid Vorbis sample count, seek table size or audio offset.");
                reader.BaseStream.Position = format.Offset + 0x40;
                byte small = reader.ReadByte();
                byte large = reader.ReadByte();
                // Vorbis block sizes are powers of two between 64 and 8,192 frames.
                if (small < 6 || large > 13 || large < small)
                    throw new InvalidDataException("Invalid Vorbis block size exponents.");
                codec = "Wwise Vorbis";
                break;

            case Pcm:
                if (format.Size is not (16 or 18) || (format.Size == 18 && reader.ReadUInt16() != 0) || bits != 16)
                    throw new InvalidDataException("Only classic 16-bit PCM with no extension is supported.");
                if (alignment != channels * 2 || byteRate != (long)rate * alignment || data.Size % alignment != 0)
                    throw new InvalidDataException("Inconsistent PCM byte rate, frame alignment or data size.");
                samples = data.Size / alignment;
                codec = "PCM16";
                break;

            default:
                throw new InvalidDataException($"Unsupported WEM format tag 0x{tag:X4}.");
        }

        var loop = sampler == null ? null : ReadLoop(sampler, samples);
        return new(codec, tag, channels, rate, samples, data.Offset, data.Size, loop);
    }

    private WemLoop? ReadLoop(Part sampler, long samples)
    {
        Select(sampler, 36);
        reader.BaseStream.Position += 28;
        uint count = reader.ReadUInt32();
        uint extra = reader.ReadUInt32();
        if (36L + 24L * count + extra != sampler.Size || count > 1)
            throw new InvalidDataException("Invalid smpl size or unsupported multiple loops.");
        if (count == 0)
            return null;

        reader.ReadUInt32(); // cue ID
        if (reader.ReadUInt32() != 0)
            throw new InvalidDataException("Only forward sample loops are supported.");
        uint start = reader.ReadUInt32();
        long exclusiveEnd = reader.ReadUInt32() + 1L;
        if (start >= exclusiveEnd || exclusiveEnd > samples)
            throw new InvalidDataException("Loop bounds exceed the sample range or are reversed.");
        return new(start, exclusiveEnd);
    }

    private void Select(Part part, int minimumSize)
    {
        Chunk = part.Name;
        ChunkOffset = part.Offset - 8;
        if (part.Size < minimumSize)
            throw new InvalidDataException($"Truncated chunk. Expected at least {minimumSize} bytes.");
        reader.BaseStream.Position = part.Offset;
    }

    private static Part Unique(Part? previous, Part part) =>
        previous == null ? part : throw new InvalidDataException($"Ambiguous duplicate {part.Name} chunk.");

    private string Tag()
    {
        Span<byte> bytes = stackalloc byte[4];
        reader.BaseStream.ReadExactly(bytes);
        return bytes.ContainsAnyExceptInRange((byte)32, (byte)126)
            ? "0x" + Convert.ToHexString(bytes)
            : Encoding.ASCII.GetString(bytes);
    }
}

namespace Reprise.Core;

internal static class WaveMetadata
{
    private const ushort Pcm = 1;
    private const ushort IeeeFloat = 3;
    private const ushort Extensible = 0xFFFE;

    public static ReplacementMetadata Read(BinaryReader reader, CancellationToken token)
    {
        var input = reader.BaseStream;
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8) || reader.ReadUInt32() != input.Length - 8 ||
            !reader.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Expected little-endian RIFF/WAVE with an exact file size.");

        long? formatOffset = null;
        uint formatSize = 0;
        uint? dataBytes = null;
        uint? fact = null;
        int chunks = 0;
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            if (++chunks > 4096 || input.Length - input.Position < 8)
                throw new InvalidDataException("Excessive WAV chunks or incomplete chunk header.");

            var tag = reader.ReadBytes(4).AsSpan();
            uint size = reader.ReadUInt32();
            long padded = (long)size + (size & 1);
            if (padded > input.Length - input.Position)
                throw new InvalidDataException("WAV chunk or pad byte exceeds file bounds.");
            long next = input.Position + padded;
            if (tag.SequenceEqual("fmt "u8))
            {
                if (formatOffset != null || size is not (16 or 18 or 40))
                    throw new InvalidDataException("Duplicate or unsupported WAV fmt layout.");
                formatOffset = input.Position;
                formatSize = size;
            }
            else if (tag.SequenceEqual("data"u8))
            {
                if (dataBytes != null || size == 0)
                    throw new InvalidDataException("Expected a single nonempty WAV data chunk.");
                dataBytes = size;
            }
            else if (tag.SequenceEqual("fact"u8))
            {
                if (fact != null || size < 4)
                    throw new InvalidDataException("Invalid or duplicate WAV fact chunk.");
                fact = reader.ReadUInt32();
            }
            input.Position = next;
        }
        if (formatOffset == null || dataBytes == null)
            throw new InvalidDataException("WAV requires both fmt and data chunks.");

        input.Position = formatOffset.Value;
        ushort codec = reader.ReadUInt16();
        ushort channels = reader.ReadUInt16();
        int rate = reader.ReadInt32();
        uint byteRate = reader.ReadUInt32();
        ushort alignment = reader.ReadUInt16();
        ushort bits = reader.ReadUInt16();
        if (codec == Extensible)
        {
            if (formatSize != 40 || reader.ReadUInt16() != 22)
                throw new InvalidDataException("Invalid extensible WAV format size.");
            ushort validBits = reader.ReadUInt16();
            reader.ReadUInt32(); // channel mask
            var subtype = new Guid(reader.ReadBytes(16));
            if (validBits == 0 || validBits > bits)
                throw new InvalidDataException("Invalid number of valid bits in extensible WAV.");
            codec = subtype == new Guid("00000001-0000-0010-8000-00aa00389b71") ? Pcm :
                subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") ? IeeeFloat :
                throw new InvalidDataException($"Unsupported extensible WAV subtype {subtype}.");
        }
        else if (formatSize == 40 || (formatSize == 18 && reader.ReadUInt16() != 0))
            throw new InvalidDataException("Unsupported WAV format extension.");

        string name = codec switch
        {
            Pcm when bits is 8 or 16 or 24 or 32 => "WAV PCM",
            IeeeFloat when bits is 32 or 64 => "WAV IEEE float",
            _ => throw new InvalidDataException($"Unsupported WAV tag 0x{codec:X4} or bit depth {bits}.")
        };
        if (channels == 0 || rate <= 0 || alignment != channels * (bits / 8) ||
            byteRate != (long)rate * alignment || dataBytes.Value % alignment != 0)
            throw new InvalidDataException("Inconsistent WAV frame alignment, channel count or sample rate.");
        long frames = dataBytes.Value / alignment;
        if (fact != null && fact != frames)
            throw new InvalidDataException("WAV fact count disagrees with complete data frames.");
        return new(name, channels, rate, frames, "WAV data frames", bits);
    }
}

using System.Buffers.Binary;

namespace Reprise.Core;

internal static class Mp3Metadata
{
    private readonly record struct Frame(int Rate, int Channels, int Samples, int Bytes, int XingOffset);
    private readonly record struct Xing(uint? FrameCount, int? Trim);

    public static ReplacementMetadata Read(BinaryReader reader, CancellationToken token)
    {
        var input = reader.BaseStream;
        long end = input.Length;
        if (end >= 128)
        {
            input.Position = end - 128;
            if (reader.ReadBytes(3).AsSpan().SequenceEqual("TAG"u8))
                end -= 128;
        }
        input.Position = 0;
        SkipId3(reader, end);
        Frame first = default;
        Xing? info = null;
        long count = 0;
        Span<byte> header = stackalloc byte[4];
        while (input.Position < end)
        {
            token.ThrowIfCancellationRequested();
            long offset = input.Position;
            if (end - offset < header.Length)
                throw new InvalidDataException("Incomplete MP3 frame header.");
            input.ReadExactly(header);
            Frame frame = ParseFrame(BinaryPrimitives.ReadUInt32BigEndian(header));
            if (frame.Bytes > end - offset)
                throw new InvalidDataException("Truncated MP3 frame.");
            if (count == 0)
            {
                first = frame;
                // Layer III frame length is bounded by the allowed bitrate and rate tables.
                input.Position = offset;
                info = ReadXing(reader.ReadBytes(frame.Bytes), frame.XingOffset);
            }
            else if (frame.Rate != first.Rate || frame.Channels != first.Channels || frame.Samples != first.Samples)
                throw new InvalidDataException("MP3 format changes between frames.");
            input.Position = offset + frame.Bytes;
            count++;
        }
        if (info != null)
            count--; // the initial Xing/Info frame contains metadata
        if (count <= 0 || count > long.MaxValue / first.Samples ||
            (info?.FrameCount is uint declared && declared != count))
            throw new InvalidDataException("Missing MP3 frames or inconsistent Xing frame count.");

        long samples = count * first.Samples - (info?.Trim ?? 0);
        if (samples <= 0)
            throw new InvalidDataException("MP3 encoder delay and padding exceed the frame count.");
        return new("MP3", first.Channels, first.Rate, samples, info?.Trim == null
            ? "Layer III frames (encoder padding unknown)" : "Layer III frames minus encoder delay and padding");
    }

    private static void SkipId3(BinaryReader reader, long end)
    {
        var input = reader.BaseStream;
        if (end < 3 || !reader.ReadBytes(3).AsSpan().SequenceEqual("ID3"u8))
        {
            input.Position = 0;
            return;
        }
        if (end < 10)
            throw new InvalidDataException("Truncated ID3v2 tag.");
        byte version = reader.ReadByte();
        byte revision = reader.ReadByte();
        byte flags = reader.ReadByte();
        if (version is < 2 or > 4 || revision == 255 || (flags & (0xFF >> version)) != 0)
            throw new InvalidDataException("Unsupported ID3v2 version or flags.");
        int length = 0;
        for (int i = 0; i < 4; i++)
        {
            byte part = reader.ReadByte();
            if (part > 127)
                throw new InvalidDataException("Invalid ID3 synchsafe size.");
            length = length * 128 + part;
        }
        bool footer = version == 4 && (flags & 0x10) != 0;
        if (length + (footer ? 10 : 0) > end - input.Position)
            throw new InvalidDataException("ID3 tag exceeds file bounds.");
        input.Position += length;
        if (footer && !reader.ReadBytes(10).AsSpan(0, 3).SequenceEqual("3DI"u8))
            throw new InvalidDataException("Invalid ID3v2 footer.");
    }

    private static Frame ParseFrame(uint header)
    {
        int version = (int)(header >> 19) & 3;
        int bitrateIndex = (int)(header >> 12) & 15;
        int rateIndex = (int)(header >> 10) & 3;
        if (header >> 21 != 0x7FF || version == 1 || ((header >> 17) & 3) != 1 ||
            bitrateIndex is 0 or 15 || rateIndex == 3)
            throw new InvalidDataException("Invalid or unsupported MPEG Layer III frame header.");

        ReadOnlySpan<int> rates = [44100, 48000, 32000];
        ReadOnlySpan<int> mpeg1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        ReadOnlySpan<int> lower = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        int rate = rates[rateIndex] / (version == 3 ? 1 : version == 2 ? 2 : 4);
        int bitrate = (version == 3 ? mpeg1 : lower)[bitrateIndex] * 1000;
        int samples = version == 3 ? 1152 : 576;
        int padding = (int)(header >> 9) & 1;
        int bytes = samples / 8 * bitrate / rate + padding;
        bool mono = ((header >> 6) & 3) == 3;
        int sideInfo = version == 3 ? (mono ? 17 : 32) : (mono ? 9 : 17);
        return new(rate, mono ? 1 : 2, samples, bytes, 4 + sideInfo);
    }

    private static Xing? ReadXing(ReadOnlySpan<byte> frame, int offset)
    {
        if (frame.Length < offset + 8)
            return null;
        var tag = frame[offset..];
        if (!tag.StartsWith("Info"u8) && !tag.StartsWith("Xing"u8))
            return null;
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(tag[4..]);
        int cursor = 8 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 2) != 0 ? 4 : 0)
            + ((flags & 4) != 0 ? 100 : 0) + ((flags & 8) != 0 ? 4 : 0);
        if (flags > 15 || cursor > tag.Length)
            throw new InvalidDataException("Unsupported or truncated Xing header.");
        uint? count = (flags & 1) != 0 ? BinaryPrimitives.ReadUInt32BigEndian(tag[8..]) : null;
        var encoder = tag[cursor..];
        if (!encoder.StartsWith("LAME"u8) && !encoder.StartsWith("Lavc"u8) && !encoder.StartsWith("Lavf"u8))
            return new(count, null);
        if (encoder.Length < 24)
            throw new InvalidDataException("Truncated MP3 delay and padding fields.");
        // Two adjacent 12-bit values in a three-byte field.
        int delay = (encoder[21] << 4) | (encoder[22] >> 4);
        int padding = ((encoder[22] & 15) << 8) | encoder[23];
        return new(count, delay + padding);
    }
}

using System.Buffers.Binary;

namespace Reprise.Core;

internal static class OggMetadata
{
    // Ogg page lengths are bounded by the 255-entry lacing table, each entry at most 255 bytes.
    private const int HeaderSize = 27;
    private const int MaxSegments = 255;
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static ReplacementMetadata Read(BinaryReader reader, CancellationToken token,
        Action<long, Span<byte>>? onPacket = null)
    {
        var input = reader.BaseStream;
        byte[] buffer = new byte[HeaderSize + MaxSegments + MaxSegments * 255];
        Span<byte> prefix = stackalloc byte[30];
        // Only the WEM writer needs complete packets. Its size prefix is 16 bits.
        byte[]? packet = onPacket == null ? null : new byte[ushort.MaxValue];
        uint serial = 0;
        long pages = 0, packets = 0, packetBytes = 0, lastGranule = 0;
        int channels = 0, rate = 0, maxFramesPerPacket = 0;
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            var header = buffer.AsSpan(0, HeaderSize);
            input.ReadExactly(header);
            if (!header[..4].SequenceEqual("OggS"u8) || header[4] != 0)
                throw new InvalidDataException("Invalid Ogg capture pattern or stream version.");

            byte flags = header[5];
            long granule = BinaryPrimitives.ReadInt64LittleEndian(header[6..]);
            uint streamId = BinaryPrimitives.ReadUInt32LittleEndian(header[14..]);
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
            if (pages == 0)
                serial = streamId;
            if ((flags & ~7) != 0 || ((flags & 2) != 0) != (pages == 0) ||
                streamId != serial || sequence != pages || ((flags & 1) != 0) != (packetBytes > 0))
                throw new InvalidDataException("Invalid Ogg sequence, continuation or multiple logical streams.");
            pages++;

            var segments = buffer.AsSpan(HeaderSize, header[26]);
            input.ReadExactly(segments);
            int bytes = 0;
            foreach (byte length in segments)
                bytes += length;
            int start = HeaderSize + segments.Length;
            input.ReadExactly(buffer.AsSpan(start, bytes));

            uint expected = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
            header.Slice(22, 4).Clear();
            uint crc = 0;
            foreach (byte value in buffer.AsSpan(0, start + bytes))
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ value];
            if (expected != crc)
                throw new InvalidDataException($"Checksum mismatch on Ogg page {sequence}.");

            long previousPackets = packets;
            foreach (byte length in segments)
            {
                if (packet != null)
                {
                    if (packetBytes + length > packet.Length)
                        throw new InvalidDataException($"Vorbis packet {packets} exceeds the WEM size limit.");
                    buffer.AsSpan(start, length).CopyTo(packet.AsSpan((int)packetBytes));
                }
                if (packetBytes < prefix.Length)
                {
                    int copied = (int)packetBytes;
                    buffer.AsSpan(start, Math.Min(length, prefix.Length - copied)).CopyTo(prefix[copied..]);
                }
                start += length;
                packetBytes += length;
                if (length == 255)
                    continue;

                if (packets < 3)
                {
                    if (packetBytes < 7 || !prefix.Slice(1, 6).SequenceEqual("vorbis"u8) ||
                        prefix[0] != 1 + 2 * packets)
                        throw new InvalidDataException("Expected Ogg Vorbis identification, comment and setup packets.");
                    if (packets == 0)
                    {
                        if (packetBytes != 30 || BinaryPrimitives.ReadUInt32LittleEndian(prefix[7..]) != 0)
                            throw new InvalidDataException("Invalid Vorbis identification packet.");
                        channels = prefix[11];
                        rate = BinaryPrimitives.ReadInt32LittleEndian(prefix[12..]);
                        int small = prefix[28] & 15, large = prefix[28] >> 4;
                        if (channels == 0 || rate <= 0 || small < 6 || large > 13 || small > large || prefix[29] != 1)
                            throw new InvalidDataException("Invalid Vorbis channel count, rate, blocks or framing bit.");
                        maxFramesPerPacket = (1 << large) / 2;
                    }
                }
                else if (packetBytes == 0 || (prefix[0] & 1) != 0)
                    throw new InvalidDataException("Invalid Vorbis audio packet header.");

                onPacket?.Invoke(packets, packet.AsSpan(0, (int)packetBytes));
                packets++;
                packetBytes = 0;
            }
            if (sequence == 0 && (packets != 1 || packetBytes != 0))
                throw new InvalidDataException("Expected the Vorbis identification packet alone on the first page.");
            bool hasFinishedPacket = packets != previousPackets;
            if (hasFinishedPacket ? granule < lastGranule || (packets <= 3 && granule != 0) : granule != -1)
                throw new InvalidDataException("Unexpected or decreasing Ogg granule position.");
            // For zero-origin Vorbis each overlapping pair contributes at most half the large block.
            if (packets > 3 && granule > (packets - 4) * maxFramesPerPacket)
                throw new InvalidDataException("Vorbis position exceeds the zero-origin packet duration bound.");
            if (granule >= 0)
                lastGranule = granule;
            if ((flags & 4) == 0)
                continue;
            if (input.Position != input.Length || packetBytes != 0 || packets < 4 || granule <= 0)
                throw new InvalidDataException("Incomplete or chained Ogg stream.");
            return new("Ogg Vorbis", channels, rate, granule, "Final Vorbis granule (zero-origin stream)");
        }
        throw new InvalidDataException("Missing Ogg end-of-stream page.");
    }

    private static uint[] BuildCrcTable()
    {
        // RFC 3533 uses the non-reflected polynomial and an initial remainder of zero.
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i << 24;
            for (int bit = 0; bit < 8; bit++)
                value = (value << 1) ^ ((value & 0x80000000) == 0 ? 0 : 0x04C11DB7u);
            table[i] = value;
        }
        return table;
    }
}

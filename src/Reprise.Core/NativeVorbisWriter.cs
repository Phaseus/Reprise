using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Reprise.Core;

/// <summary>Repack libvorbis quality 9 as modified Vorbis for the verified 0x42 WEM layout.</summary>
// Adapted from kamus1/wem-encoder (see NativeVorbis-NOTICES.txt and docs/audio-conversion.md).
internal sealed class NativeVorbisWriter
{
    private const int SeekFrames = 16384;
    private const int HeaderBytes = 94; // RIFF/WAVE + fmt header and 66 bytes + data header
    private const byte ShortExponent = 8, LongExponent = 11;
    private const int MaxFramesPerPacket = (1 << LongExponent) / 2;

    // wem.py strip_setup output for the exact libvorbis setups below. The decoder workspace
    // sizes and packed channel configurations match the corresponding v145 reference media.
    private sealed record Profile(string SetupDigest, byte[] Setup, uint ChannelConfig, int Allocation, int Allocation64);
    private static readonly Profile Mono = new(
        "AF061F5B28BD5222874BDC0E9EB19D0C7F8FB2A7066218F48D4B609211B2CC68",
        Convert.FromBase64String(
            "KzLMQEMNNtyAQw467MBDDz78AEQQQgxBRBFGHIFEEkoswQRIIYk0EkklmXQSSimptBJLLbn00keB" +
            "gQiZCQQKoMBABgAcICRIAQCFBYaO4SIgIJeQUWBQOCack06LIERmiETEYpCYUA0UFdMBwOICQz4A" +
            "ZGhspF1cQJcBLujirgMhBCEIQSwOoIAEHJxwwxNveMINTtApKnUQAAAAIADAAwBAsgFERDMzx9Hh" +
            "8QESIjJCUmJygpKiEgAAAAABwAcAQLICREQzM8fR4fEBEiIyQlJicoKSohIAAAAAAAQEBAAGAA=="),
        0x4101, 21480, 21976);
    private static readonly Profile Stereo = new(
        "ED7D2843AB817F5A70733811999AB8037C706F5B5D8F52F1A015D653568FDB6D",
        Convert.FromBase64String(
            "KzLMQEMNNtyAQw467MBDDz78AEQQQgxBRBFGHIFEEkoswUSA8s1HX3323Ydffvrtx19//v0HYHyB" +
            "gQiZCQQKoMBABgAcICRIAQCFBYaO4SIgIJeQUWBQOCack06LIERmiETEYpCYUA0UFdMBwOICQz4A" +
            "ZGhspF1cQJcBLujirgMhBCEIQSwOoIAEHJxwwxNveMINTtApKnUgAAAAQADAAwBAsgFERDMzx9Hh" +
            "8QESIjJCUmJygpKiIgAAAAACwAcAQLICREQzM8fR4fEBEiIyQlJicoKSohIIIAAAAAIIQEBAAGAA"),
        0x3102, 19776, 20272);

    private readonly List<(ushort Frames, ushort Bytes)> seek = [];
    private Profile profile = null!; // Identification always precedes setup and audio.
    private int previousBlock, framesSinceSeek, maxPacket;
    private long decoded, position, lastSeek;

    internal static void Write(string ogg, string target, CancellationToken token)
    {
        using var reader = new BinaryReader(File.OpenRead(ogg));
        var layout = new NativeVorbisWriter();
        // The seek table precedes the audio. Keep only its entries and replay the locked input.
        var metadata = OggMetadata.Read(reader, token, layout.Measure);
        long trim = layout.decoded - metadata.SampleCount;
        if (trim is < 0 or > MaxFramesPerPacket || metadata.SampleCount > int.MaxValue)
            throw new InvalidDataException("Vorbis granule does not match the decoded WEM frame count.");

        reader.BaseStream.Position = 0;
        using var writer = new BinaryWriter(new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        layout.WriteHeader(writer, metadata, (ushort)trim);
        long expectedLength = HeaderBytes + layout.seek.Count * 4 + layout.position;
        var replay = OggMetadata.Read(reader, token, (index, packet) =>
        {
            if (index < 3) return;
            ModifyPacket(packet);
            writer.Write((ushort)packet.Length);
            writer.Write(packet);
        });
        if (metadata != replay || writer.BaseStream.Position != expectedLength)
            throw new InvalidDataException("Vorbis stream changed during WEM encoding.");
    }

    internal static void CheckFormat(int rate, int channels)
    {
        if (channels is not (1 or 2) || rate is not (44100 or 48000))
            throw new InvalidDataException("Native WEM export requires mono or stereo at 44.1 or 48 kHz.");
    }

    private void Measure(long index, Span<byte> packet)
    {
        if (index == 0)
        {
            int rate = BinaryPrimitives.ReadInt32LittleEndian(packet[12..]);
            CheckFormat(rate, packet[11]);
            if (packet[28] != (LongExponent << 4 | ShortExponent))
                throw new InvalidDataException("Native WEM export requires 256 and 2048 frame Vorbis blocks.");
            profile = packet[11] == 1 ? Mono : Stereo;
            return;
        }
        if (index == 1) return;
        if (index == 2)
        {
            if (Convert.ToHexString(SHA256.HashData(packet)) != profile.SetupDigest)
                throw new InvalidDataException("Unsupported Vorbis setup. Use Install FFmpeg in Game settings for a tested libvorbis build.");
            position = 2 + profile.Setup.Length;
            return;
        }

        // The first block primes the decoder. Each overlap adds a quarter of each block in frames.
        int block = 1 << ((packet[0] & 2) == 0 ? ShortExponent : LongExponent);
        int frames = previousBlock == 0 ? 0 : (previousBlock + block) / 4;
        previousBlock = block;
        decoded += frames;
        framesSinceSeek += frames;
        if (framesSinceSeek >= SeekFrames)
        {
            // Include this packet's frames but point to its start, relative to the last entry.
            if (position - lastSeek > ushort.MaxValue)
                throw new InvalidDataException("Vorbis seek distance exceeds the WEM 16-bit limit.");
            seek.Add(((ushort)framesSinceSeek, (ushort)(position - lastSeek)));
            lastSeek = position;
            framesSinceSeek = 0;
        }
        maxPacket = Math.Max(maxPacket, packet.Length);
        position += 2 + packet.Length;
        if (decoded > int.MaxValue || position > uint.MaxValue)
            throw new InvalidDataException("Vorbis stream exceeds the supported WEM size.");
    }

    private static void ModifyPacket(Span<byte> packet)
    {
        // Two modes, LSB first. Keep the mode in bit 0, discard the packet type and
        // (for long blocks) both window flags. Zero-fill the unused high bits.
        int mode = (packet[0] >> 1) & 1;
        int shift = mode == 0 ? 1 : 3;
        for (int i = 0; i < packet.Length - 1; i++)
            packet[i] = (byte)((packet[i] >> shift) | (packet[i + 1] << (8 - shift)));
        packet[^1] >>= shift;
        packet[0] = (byte)((packet[0] & ~1) | mode);
    }

    private void WriteHeader(BinaryWriter writer, ReplacementMetadata audio, ushort trim)
    {
        int seekBytes = seek.Count * 4;
        int firstPacket = 2 + profile.Setup.Length;
        uint dataSize = checked((uint)(seekBytes + position));
        uint hash = 0x811C9DC5; // FNV-1 of the stripped setup, excluding its length
        foreach (byte b in profile.Setup)
            hash = unchecked(hash * 0x01000193) ^ b;

        writer.Write("RIFF"u8);
        writer.Write(checked(dataSize + HeaderBytes - 8));
        writer.Write("WAVEfmt "u8);
        writer.Write(0x42);
        writer.Write((ushort)0xFFFF);
        writer.Write((ushort)audio.Channels);
        writer.Write(audio.SampleRateHz);
        writer.Write(checked((uint)(position * audio.SampleRateHz / audio.SampleCount)));
        writer.Write(0); // block alignment and bits per sample
        writer.Write(0x30); // extension size and zero extension flags
        writer.Write(profile.ChannelConfig);
        writer.Write((int)audio.SampleCount);
        writer.Write(firstPacket);
        writer.Write((uint)position);
        writer.Write((ushort)0);
        writer.Write(trim);
        writer.Write(seekBytes);
        writer.Write(seekBytes + firstPacket);
        writer.Write((ushort)maxPacket);
        writer.Write(trim);
        writer.Write(profile.Allocation);
        writer.Write(profile.Allocation64);
        writer.Write(hash);
        writer.Write(ShortExponent);
        writer.Write(LongExponent);
        writer.Write("data"u8);
        writer.Write(dataSize);
        foreach (var entry in seek)
        {
            writer.Write(entry.Frames);
            writer.Write(entry.Bytes);
        }
        writer.Write((ushort)profile.Setup.Length);
        writer.Write(profile.Setup);
    }
}

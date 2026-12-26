using static Reprise.Core.Tests.Fixture;

namespace Reprise.Core.Tests;

internal static class WemFixture
{
    internal static byte[] Riff(params byte[][] chunks) =>
        Chunk("RIFF", [.. "WAVE"u8, .. chunks.SelectMany(chunk => chunk)]);

    // Metadata only. 4,801 frames at 4 kHz give the synthetic track's 1,200.25 ms.
    internal static byte[] Format(int samples = 4801, uint rate = 4000, ushort channels = 2,
        uint seekSize = 0, uint audioStart = 2, ushort tag = 0xFFFF, ushort extension = 48,
        byte small = 8, byte large = 11) => Chunk("fmt ", Bytes(w =>
    {
        w.Write(tag);
        w.Write(channels);
        w.Write(rate);
        w.Write(0u); // average byte rate
        w.Write(0u); // block alignment and bit depth
        w.Write(extension);
        w.Write(new byte[6]);
        w.Write(samples);
        w.Write(new byte[12]);
        w.Write(seekSize);
        w.Write(audioStart);
        w.Write(new byte[16]);
        w.Write(small);
        w.Write(large);
    }));

    internal static byte[] Data() => Chunk("data", [1, 2, 3, 4, 5]);

    internal static byte[] Sampler(uint start, uint end, uint loopCount = 1) => Chunk("smpl", Bytes(w =>
    {
        w.Write(new byte[28]);
        w.Write(loopCount);
        w.Write(new byte[12]);
        w.Write(start);
        w.Write(end);
        w.Write(new byte[8]);
    }));

    internal static byte[] Pcm(ushort alignment = 4, int length = 8) => Riff(Chunk("fmt ", Bytes(w =>
    {
        w.Write((ushort)1);
        w.Write((ushort)2);
        w.Write(48000u);
        w.Write(192000u);
        w.Write(alignment);
        w.Write((ushort)16);
    })), Chunk("data", new byte[length]));
}

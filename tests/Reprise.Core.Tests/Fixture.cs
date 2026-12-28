using System.Text;

namespace Reprise.Core.Tests;

internal static class Fixture
{
    public static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    public static byte[] Chunk(string tag, byte[] payload, uint? length = null) => Bytes(w =>
    {
        w.Write(Encoding.ASCII.GetBytes(tag));
        w.Write(length ?? (uint)payload.Length);
        w.Write(payload);
    });

    public static byte[] Header(uint version = 145, int padding = 0) => Chunk("BKHD", Bytes(w =>
    {
        w.Write(version);
        w.Write(0xCAFE_F00Du);
        w.Write(new byte[32 + padding]);
    }));

    public static byte[] Index(uint start = 1, uint length = 3) =>
        Chunk("DIDX", Bytes(w => { w.Write(57u); w.Write(start); w.Write(length); }));

    public static byte[] Names(byte nameSize = 3) =>
        Chunk("STID", Bytes(w =>
        {
            w.Write(1u);
            w.Write(1u);
            w.Write(99u);
            w.Write(nameSize);
            w.Write("Bnk"u8);
        }));

    public static byte[] Objects(params byte[][] objects) => Chunk("HIRC", Bytes(w =>
    {
        w.Write(objects.Length);
        foreach (byte[] item in objects)
            w.Write(item);
    }));

    public static byte[] Item(byte type, uint id, byte[]? body = null, uint? length = null) => Bytes(w =>
    {
        w.Write(type);
        w.Write(length ?? (uint)(4 + (body?.Length ?? 0)));
        w.Write(id);
        if (body != null)
            w.Write(body);
    });

    public static byte[] Track(uint clipSource = 57, double duration = 1200.25,
        uint plugin = 0x00040001, byte streamType = 2, uint memorySize = 0, uint sourceId = 57,
        double beginTrim = 12.125, double endTrim = 0) => Item(11, 123, Bytes(w =>
    {
        w.Write((byte)0); // flags
        w.Write(1u); // source count
        w.Write(plugin);
        w.Write(streamType);
        w.Write(sourceId);
        w.Write(memorySize);
        w.Write((byte)0);
        w.Write(1u); // clip count
        w.Write(0u); // sub-track
        w.Write(clipSource);
        w.Write(0u); // event
        w.Write(-beginTrim);
        w.Write(beginTrim);
        w.Write(endTrim);
        w.Write(duration);
        w.Write(1u); // sub-track count
    }));
}

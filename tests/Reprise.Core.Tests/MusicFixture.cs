using static Reprise.Core.Tests.Fixture;

namespace Reprise.Core.Tests;

internal static class MusicFixture
{
    internal static byte[] Event(params uint[] actions) => Item(4, 100, Bytes(w =>
    {
        if (actions.Length >= 128)
            w.Write((byte)(0x80 | (actions.Length >> 7)));
        w.Write((byte)(actions.Length & 127));
        foreach (uint action in actions)
            w.Write(action);
    }));

    internal static byte[] Action(uint target = 30, bool seek = false) => Item(3, seek ? 21u : 20u, Bytes(w =>
    {
        w.Write((ushort)(seek ? 0x1E03 : 0x0403));
        w.Write(target);
        w.Write((byte)0);
        w.Write((byte)1); // one property
        w.Write((byte)16);
        w.Write(500);
        w.Write((byte)0); // no ranges
        if (seek)
        {
            w.Write(true);
            w.Write(0.75f);
            w.Write(0f);
            w.Write(0f);
            w.Write(false);
            w.Write((byte)0);
        }
        else
        {
            w.Write((byte)4);
            w.Write(0xCAFE_F00Du);
            w.Write(30u);
        }
    }));

    private static void NodeBase(BinaryWriter w, uint parent, bool curve = false)
    {
        w.Write(new byte[5]); // FX, metadata and attachment
        w.Write(0u); // bus
        w.Write(parent);
        w.Write(new byte[3]); // priority and two property counts
        if (curve)
            w.Write(new byte[] { 3, 8 });
        else
            w.Write((byte)0);
        w.Write(new byte[5]); // auxiliary sends and reflections
        w.Write(new byte[6]); // advanced settings
        w.Write(new byte[2]); // state counts
        w.Write((ushort)(curve ? 1 : 0));
        if (curve)
        {
            w.Write(900u);
            w.Write(new byte[] { 0, 3, 13 });
            w.Write(1u);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write(1f);
            w.Write(0.5f);
            w.Write(4u);
        }
    }

    internal static byte[] FullTrack(uint parent = 50, uint automationIndex = 0, byte streamType = 2,
        uint memorySize = 0) => Item(11, 123, Bytes(w =>
    {
        w.Write(Track(streamType: streamType, memorySize: memorySize)[9..]); // payload after its ID
        w.Write(1u); // one automation
        w.Write(automationIndex);
        w.Write(0u);
        w.Write(1u);
        w.Write(new byte[12]);
        NodeBase(w, parent);
        w.Write((byte)0); // normal
        w.Write(-2);
    }));

    private static void Node(BinaryWriter w, uint parent, uint child, bool curve = false)
    {
        w.Write((byte)0);
        NodeBase(w, parent, curve);
        w.Write(1u);
        w.Write(child);
        w.Write(1000.0);
        w.Write(0.0);
        w.Write(120f);
        w.Write(new byte[] { 4, 4, 1 });
        w.Write(0u); // no stingers
    }

    internal static byte[] Segment(double duration = 1188.125, double exit = 1100, uint count = 2,
        bool terminate = true, uint parent = 40) => Item(10, 50, Bytes(w =>
    {
        Node(w, parent, 123);
        w.Write(duration);
        w.Write(count);
        if (count == 0)
            return;
        w.Write(55u);
        w.Write(50.125);
        w.Write("in\0"u8);
        w.Write(56u);
        w.Write(exit);
        w.Write("out"u8);
        if (terminate)
            w.Write((byte)0);
    }));

    private static void Rules(BinaryWriter w, uint sync, bool transitionObject = false)
    {
        w.Write(1u);
        w.Write(1u);
        w.Write(uint.MaxValue);
        w.Write(1u);
        w.Write(50u);
        w.Write(100);
        w.Write(4u);
        w.Write(-30);
        w.Write(sync);
        w.Write(0u);
        w.Write(true);
        w.Write(250);
        w.Write(4u);
        w.Write(0);
        w.Write(0u);
        w.Write(0u);
        w.Write((ushort)0);
        w.Write((ushort)0);
        w.Write(false);
        w.Write(false);
        w.Write(transitionObject);
    }

    internal static byte[] Playlist(uint childCount = 1, bool transitionObject = false) => Item(13, 40, Bytes(w =>
    {
        Node(w, 30, 50);
        Rules(w, 7, transitionObject);
        w.Write(2u);
        w.Write(0u);
        w.Write(400u);
        w.Write(childCount);
        w.Write(new byte[18]);
        w.Write(50u);
        w.Write(401u);
        w.Write(0u);
        w.Write(-1);
        w.Write((short)3);
        w.Write(new byte[12]);
    }));

    internal static byte[] Switch(uint child = 40, uint target = 40, uint depth = 1,
        ushort index = 1, uint size = 24) => Item(12, 30, Bytes(w =>
    {
        Node(w, 0, child, curve: true);
        Rules(w, 0);
        w.Write(true);
        w.Write(depth);
        w.Write(100u); // switch group ID can equal event ID
        w.Write((byte)0);
        w.Write(size);
        w.Write((byte)0);
        w.Write(0u);
        w.Write(index);
        w.Write((ushort)1);
        w.Write(0u);
        w.Write(88u);
        w.Write(target);
        w.Write((ushort)50);
        w.Write((ushort)100);
    }));
}

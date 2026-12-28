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

    private static void Node(BinaryWriter w, uint parent, uint child, bool curve = false, uint? second = null)
    {
        w.Write((byte)0);
        NodeBase(w, parent, curve);
        w.Write(second == null ? 1u : 2u);
        w.Write(child);
        if (second is uint other)
            w.Write(other);
        w.Write(1000.0);
        w.Write(0.0);
        w.Write(120f);
        w.Write(new byte[] { 4, 4, 1 });
        w.Write(0u); // no stingers
    }

    internal static byte[] Segment(double duration = 1188.125, double exit = 1100, uint count = 2,
        bool terminate = true, uint parent = 40, uint id = 50, uint track = 123,
        double entry = 50.125) => Item(10, id, Bytes(w =>
    {
        Node(w, parent, track);
        w.Write(duration);
        w.Write(count);
        if (count == 0)
            return;
        w.Write(55u);
        w.Write(entry);
        w.Write("in\0"u8);
        w.Write(56u);
        w.Write(exit);
        w.Write("out"u8);
        if (terminate)
            w.Write((byte)0);
    }));

    private static void Rules(BinaryWriter w, uint sync, bool transitionObject = false, bool seamless = false, bool playPreEntry = false)
    {
        w.Write(1u);
        w.Write(1u);
        w.Write(uint.MaxValue);
        w.Write(1u);
        w.Write(seamless ? uint.MaxValue : 50u);
        w.Write(seamless ? 0 : 100);
        w.Write(4u);
        w.Write(seamless ? 0 : -30);
        w.Write(sync);
        w.Write(0u);
        w.Write(true);
        w.Write(seamless ? 0 : 250);
        w.Write(4u);
        w.Write(0);
        w.Write(0u);
        w.Write(0u);
        w.Write((ushort)0);
        w.Write((ushort)0);
        w.Write(playPreEntry);
        w.Write(false);
        w.Write(transitionObject);
    }

    internal static byte[] SinglePlaylist(bool preEntry = true, Action<BinaryWriter>? automation = null, uint memorySize = 0)
    {
        var track = Item(11, 123, Bytes(w =>
        {
            w.Write(Track(58, 1200.25, sourceId: 58, streamType: memorySize == 0 ? (byte)2 : (byte)0, memorySize: memorySize)[9..]);
            if (automation == null) w.Write(0u);
            else automation(w);
            NodeBase(w, 50);
            w.Write(new byte[5]);
        }));
        var playlist = Item(13, 40, Bytes(w =>
        {
            Node(w, 30, 50);
            Rules(w, 7, seamless: true, playPreEntry: preEntry);
            w.Write(2u);
            w.Write(0u); w.Write(400u); w.Write(1u); w.Write(0); w.Write((short)1);
            w.Write(new byte[12]);
            w.Write(50u); w.Write(401u); w.Write(0u); w.Write(-1); w.Write((short)0);
            w.Write(new byte[12]);
        }));
        return [.. Header(), .. Objects(Event(20), Action(), Switch(), playlist, Segment(), track)];
    }

    internal static byte[] Pair(short themeLoop = 0, bool seamless = true, byte streamType = 2,
        bool repeatedPlay = false, uint memorySize = 0, double themeExit = 500,
        Action<BinaryWriter, uint>? envelopes = null, bool padded = false, double introTrim = 0)
    {
        byte[] LeafTrack(uint id, uint parent, uint source, double duration) => Item(11, id, Bytes(w =>
        {
            w.Write(Track(source, duration, streamType: streamType, memorySize: memorySize,
                sourceId: source, beginTrim: padded && source == 58 ? -20 : 0,
                endTrim: source == 57 ? introTrim : padded ? 5 : 0)[9..]);
            if (envelopes == null) w.Write(0u);
            else envelopes(w, source);
            NodeBase(w, parent);
            w.Write(new byte[5]);
        }));

        byte[] sequence = Item(13, 40, Bytes(w =>
        {
            // Child order is deliberately opposite the playlist playback order.
            Node(w, 30, 51, second: 50);
            Rules(w, 7, seamless: seamless);
            w.Write(3u);
            void Entry(uint segment, uint item, short loops)
            {
                w.Write(segment);
                w.Write(item);
                w.Write(segment == 0 ? 2u : 0);
                w.Write(segment == 0 ? 0 : -1);
                w.Write(loops);
                w.Write(new byte[12]);
            }
            Entry(0, 400, 1);
            Entry(50, 401, 1);
            Entry(51, 402, themeLoop);
        }));
        var start = repeatedPlay ? Event(20, 20) : Event(20);
        return [.. Header(), .. Objects(start, Action(), Switch(), sequence,
            Segment(100.125, 100.125, entry: 0), LeafTrack(123, 50, 57, 100.125 - introTrim),
            Segment(500, themeExit, id: 51, track: 124, entry: padded ? 22 : 0), LeafTrack(124, 51, 58, padded ? 475 : 500))];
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

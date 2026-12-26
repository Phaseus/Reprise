using System.Text;

namespace Reprise.Core;

internal sealed partial class BankParser
{
    private const int MaxMarkerNameBytes = 4096;
    private int remainingMarkerBytes = 1024 * 1024;
    private static readonly UTF8Encoding MarkerEncoding = new(false, true);

    private sealed class UnsupportedMusicLayout(string message) : Exception(message);

    private void ReadMusicObject(Region body, MusicHierarchy music, byte type, uint id, long offset)
    {
        switch (type)
        {
            case 3:
                music.Actions.Add(ReadAction(body, id));
                break;
            case 4:
                var actions = ReadIds(body, body.VariableUInt(), "event action");
                RequireEnd(body);
                music.Events.Add(new(id, actions, offset));
                break;
            case 10 or 12 or 13:
                var node = ReadNode(body, id, type, offset);
                RequireEnd(body);
                music.Nodes.Add(node);
                break;
        }
    }

    private static void RequireEnd(Region body)
    {
        if (body.Remaining != 0)
            throw new InvalidDataException($"Unexpected {body.Remaining} trailing bytes in music structure.");
    }

    private List<uint> ReadIds(Region body, uint count, string kind)
    {
        CheckCount(body, count, 4, kind);
        var ids = new List<uint>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            ids.Add(body.UInt32());
        }
        return ids;
    }

    private MusicAction ReadAction(Region body, uint id)
    {
        ushort opcode = body.UInt16();
        string kind = opcode switch
        {
            0x0403 => "Play",
            0x1E02 or 0x1E03 => "Seek",
            _ => throw new UnsupportedMusicLayout($"Unsupported opcode 0x{opcode:X4}.")
        };
        long targetOffset = Position;
        uint target = body.UInt32();
        if (body.Byte() != 0)
            throw new UnsupportedMusicLayout("Unsupported action target flags.");
        SkipProperties(body);

        uint? bankId = null;
        SeekParameters? seek = null;
        if (kind == "Play")
        {
            body.Byte(); // fade curve
            bankId = body.UInt32();
            body.UInt32(); // bank type
        }
        else
        {
            bool relative = body.Flag();
            long valueOffset = Position;
            seek = new(relative, body.Single(), body.Single(), body.Single(), body.Flag(), valueOffset);
            if (body.VariableUInt() != 0)
                throw new UnsupportedMusicLayout("Seek exception lists are unsupported.");
        }
        RequireEnd(body);
        return new(id, opcode, kind, target, targetOffset, bankId, seek);
    }

    private void ReadTrackSettings(Region body, MusicHierarchy music, uint id, uint clipCount)
    {
        uint automations = body.UInt32();
        CheckCount(body, automations, 12, "clip automation");
        var curves = new List<ClipAutomation>();
        for (int i = 0; i < automations; i++)
        {
            token.ThrowIfCancellationRequested();
            uint clipIndex = body.UInt32();
            if (clipIndex >= clipCount)
                throw new InvalidDataException("Automation references a nonexistent clip.");
            uint type = body.UInt32();
            uint points = body.UInt32();
            CheckCount(body, points, 12, "automation point");
            var values = new List<AutomationPoint>();
            for (int point = 0; point < points; point++)
            {
                token.ThrowIfCancellationRequested();
                long offset = Position;
                values.Add(new(body.Single(), body.Single(), body.UInt32(), offset));
            }
            curves.Add(new(clipIndex, type, values));
        }
        uint parent = ReadNodeBase(body, out _);
        byte trackType = body.Byte();
        if (trackType != 0)
            throw new UnsupportedMusicLayout($"Unsupported track type {trackType}.");
        int lookAhead = body.Int32();
        RequireEnd(body);
        music.Tracks.Add(new(id, parent, trackType, lookAhead) { Automations = curves });
    }

    private MusicNode ReadNode(Region body, uint id, byte type, long offset)
    {
        body.Byte(); // music flags
        uint parent = ReadNodeBase(body, out var curves);
        var children = ReadIds(body, body.UInt32(), "music child");
        var meter = new MusicMeter(body.Milliseconds(), body.Milliseconds(), body.Single(),
            body.Byte(), body.Byte(), body.Byte());
        if (body.UInt32() != 0)
            throw new UnsupportedMusicLayout("Stingers are unsupported.");

        if (type == 10)
            return new(id, parent, "Segment", children, meter, curves, offset) { Timing = ReadTiming(body) };

        var rules = ReadRules(body);
        if (type == 12)
            return new(id, parent, "Switch", children, meter, curves, offset)
                { Rules = rules, Switch = ReadSwitch(body) };
        return new(id, parent, "Playlist", children, meter, curves, offset)
            { Rules = rules, Playlist = ReadPlaylist(body) };
    }

    // v145 parameter node. Accept only layouts whose variable sections we can walk exactly.
    private uint ReadNodeBase(Region body, out List<ParameterCurve> curves)
    {
        body.Byte(); // override parent FX
        if (body.Byte() != 0)
            throw new UnsupportedMusicLayout("Effect slots are unsupported.");
        body.Byte(); // override metadata
        if (body.Byte() != 0)
            throw new UnsupportedMusicLayout("Metadata slots are unsupported.");
        body.Byte(); // attachment overrides
        body.UInt32(); // override bus
        uint parent = body.UInt32();
        body.Byte(); // priority flags
        SkipProperties(body);
        byte positioning = body.Byte();
        if (positioning != 0 && !(positioning == 3 && body.Byte() == 8))
            throw new UnsupportedMusicLayout($"Unsupported positioning flags {positioning}.");
        if (body.Byte() != 0)
            throw new UnsupportedMusicLayout("Unsupported auxiliary send flags.");
        body.UInt32(); // reflections bus
        body.Child(6).SkipRest(); // virtual voice / instance limits, two flag bytes, threshold behavior
        if (body.VariableUInt() != 0 || body.VariableUInt() != 0)
            throw new UnsupportedMusicLayout("State properties or groups are unsupported.");

        curves = [];
        ushort count = body.UInt16();
        CheckCount(body, count, 14, "parameter curve");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            uint controlId = body.UInt32();
            body.Byte(); // control type
            body.Byte(); // accumulation mode
            uint parameter = body.VariableUInt();
            body.UInt32(); // curve ID
            byte scaling = body.Byte();
            ushort pointCount = body.UInt16();
            CheckCount(body, pointCount, 12, "parameter point");
            var points = new List<CurvePoint>();
            for (int j = 0; j < pointCount; j++)
                points.Add(new(body.Single(), body.Single(), body.UInt32()));
            curves.Add(new(controlId, parameter, scaling, points));
        }
        return parent;
    }

    private static void SkipProperties(Region body)
    {
        // Each bundle groups byte IDs first, then four-byte values or pairs of values.
        body.Child(body.Byte() * 5u).SkipRest();
        body.Child(body.Byte() * 9u).SkipRest();
    }

    private SegmentTiming ReadTiming(Region body)
    {
        long durationOffset = Position;
        double duration = body.Milliseconds();
        if (duration < 0)
            throw new InvalidDataException("Negative segment duration.");
        uint count = body.UInt32();
        CheckCount(body, count, 13, "marker");
        var markers = new List<MusicMarker>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            uint id = body.UInt32();
            double time = body.Milliseconds();
            if (time < 0 || time > duration || (markers.Count > 0 && time < markers[^1].PositionMs))
                throw new InvalidDataException($"Marker {id} is outside the segment or out of order.");
            markers.Add(new(id, time, ReadMarkerName(body), offset));
        }
        return new(duration, durationOffset, markers);
    }

    private string ReadMarkerName(Region body)
    {
        var bytes = new List<byte>();
        while (bytes.Count <= MaxMarkerNameBytes)
        {
            byte value = body.Byte();
            if (value == 0)
            {
                try
                {
                    return MarkerEncoding.GetString(bytes.ToArray());
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidDataException("Invalid UTF-8 marker name.", ex);
                }
            }
            if (remainingMarkerBytes == 0)
                throw new InvalidDataException("Bank exceeds the marker name byte limit.");
            remainingMarkerBytes--;
            bytes.Add(value);
        }
        throw new InvalidDataException("Marker name exceeds the inspection limit.");
    }
}

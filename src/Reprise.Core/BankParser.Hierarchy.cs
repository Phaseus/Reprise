namespace Reprise.Core;

internal sealed partial class BankParser
{
    private const byte MusicTrackType = 11;

    private void ReadHierarchy(Region input)
    {
        uint count = input.UInt32();
        // Type byte, payload size, and at least an object ID.
        CheckCount(input, count, 9, "HIRC object");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            byte type = input.Byte();
            uint size = input.UInt32();
            if (size < sizeof(uint))
                throw new InvalidDataException($"Object {i} size {size} cannot contain an ID.");

            var body = input.Child(size);
            uint id = body.UInt32();
            string? name = TypeName(type);
            report.Objects.Add(new(type, name, id, offset, size));
            if (name == null)
                Warn($"Unknown HIRC type {type} for object {id}.", "HIRC", offset);
            try
            {
                if (type == MusicTrackType)
                    ReadTrack(body, id);
                else if (report.Music is { } music)
                    ReadMusicObject(body, music, type, id, offset);
            }
            catch (UnsupportedMusicLayout ex)
            {
                Warn($"{name} {id}: {ex.Message} Skipping remaining data.", "HIRC", Position);
            }
            catch (InvalidDataException ex)
            {
                Error($"{name} {id} at {offset}: {ex.Message}", "HIRC", Position);
            }
            body.SkipRest();
        }
        CheckTrailing(input, "HIRC");
    }

    private void ReadTrack(Region body, uint trackId)
    {
        body.Byte(); // MIDI override flags
        uint sources = body.UInt32();
        CheckCount(body, sources, 14, "track source");
        var sourceIds = new HashSet<uint>();
        for (int i = 0; i < sources; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            uint plugin = body.UInt32();
            byte streamType = body.Byte();
            uint source = body.UInt32();
            uint inMemorySize = body.UInt32();
            byte flags = body.Byte();
            report.Sources.Add(new(trackId, source, plugin, streamType, inMemorySize, flags, offset));
            sourceIds.Add(source);
            if (streamType > 2)
                Warn($"Unknown stream type {streamType} on track {trackId}.", "HIRC", offset);

            // The low nibble distinguishes codecs from plug-ins with variable parameter blocks.
            if ((plugin & 0xF) != 1)
            {
                Warn($"Unsupported source plug-in 0x{plugin:X8} on track {trackId}. Skipping track remainder.",
                    "HIRC", offset);
                return;
            }
        }

        uint clips = body.UInt32();
        // Three 32-bit fields followed by four 64-bit times.
        CheckCount(body, clips, 44, "clip");
        for (int i = 0; i < clips; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            uint subTrack = body.UInt32();
            uint source = body.UInt32();
            uint eventId = body.UInt32();
            var clip = new MusicClip(trackId, subTrack, source, eventId, body.Milliseconds(),
                body.Milliseconds(), body.Milliseconds(), body.Milliseconds(), offset);
            if (clip.SourceDurationMs < 0)
                throw new InvalidDataException("Negative source duration.");
            report.Clips.Add(clip);
            if (source != 0 && !sourceIds.Contains(source))
                Warn($"Clip on track {trackId} references missing track source {source}.", "HIRC", offset);
        }
        if (clips > 0)
            body.UInt32(); // number of sub-tracks
        if (report.Music is { } music)
            ReadTrackSettings(body, music, trackId, clips);
    }

    private static string? TypeName(byte type) => type switch
    {
        1 => "State",
        2 => "Sound",
        3 => "Action",
        4 => "Event",
        5 => "Random/Sequence Container",
        6 => "Switch Container",
        7 => "Actor-Mixer",
        8 => "Audio Bus",
        9 => "Layer Container",
        10 => "Music Segment",
        MusicTrackType => "Music Track",
        12 => "Music Switch Container",
        13 => "Music Playlist Container (Random/Sequence)",
        14 => "Attenuation",
        15 => "Dialogue Event",
        16 => "Effect ShareSet",
        17 => "Custom Effect",
        18 => "Auxiliary Bus",
        19 => "LFO",
        20 => "Envelope",
        21 => "Audio Device",
        22 => "Time Modulator",
        _ => null
    };
}

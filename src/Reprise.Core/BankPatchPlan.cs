using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace Reprise.Core;

[JsonConverter(typeof(JsonStringEnumConverter<BankField>))]
public enum BankField { ClipSourceDurationMs, SegmentDurationMs, ExitPositionMs, PlaylistLoop, InMemoryMediaSize,
    ClipPlayAtMs, BeginTrimMs, EndTrimMs, EntryPositionMs, PlayPreEntry, AutomationSeconds, AutomationValue }

/// <summary>One fixed-width v145 field. Offset is absolute from the start of the bank.</summary>
public sealed record BankEdit(BankField Field, uint ObjectId, uint? ItemId, long Offset,
    double Before, double After)
{
    public int Width => Field switch
    {
        BankField.AutomationSeconds or BankField.AutomationValue => sizeof(float),
        BankField.PlayPreEntry => sizeof(byte),
        BankField.PlaylistLoop => sizeof(short),
        BankField.InMemoryMediaSize => sizeof(uint),
        _ => sizeof(double)
    };

    internal void Encode(Span<byte> destination, double value)
    {
        if (Field is BankField.AutomationSeconds or BankField.AutomationValue)
            BinaryPrimitives.WriteSingleLittleEndian(destination, (float)value);
        else if (Field == BankField.PlayPreEntry)
            destination[0] = checked((byte)value);
        else if (Field == BankField.PlaylistLoop)
            BinaryPrimitives.WriteInt16LittleEndian(destination, checked((short)value));
        else if (Field == BankField.InMemoryMediaSize)
            BinaryPrimitives.WriteUInt32LittleEndian(destination, checked((uint)value));
        else
            BinaryPrimitives.WriteDoubleLittleEndian(destination, value);
    }
}

internal static class BankPatchPlan
{
    // v145 AkTrackSrcInfo starts with three u32s and three doubles before fSrcDuration.
    private const int ClipDurationOffset = 3 * sizeof(uint) + 3 * sizeof(double);
    private const int MarkerPositionOffset = sizeof(uint);
    private const int PlaylistLoopOffset = 4 * sizeof(uint);
    // v145 track source: codec plug-in, stream type, media ID, in-memory byte count.
    private const int MediaSizeOffset = sizeof(uint) + sizeof(byte) + sizeof(uint);

    internal static BankEdit[] Create(BankReport bank, SimulationReport preview, bool repeatFullSong,
        IReadOnlyDictionary<uint, uint>? encodedSizes = null)
    {
        if (bank.HasErrors || bank.Version != 145 || bank.Music == null || preview.Main == null)
            throw new InvalidDataException("A successfully inspected little-endian v145 music bank is required.");

        var music = bank.Music;
        // An opaque HIRC source or parent could hide a second use of the target.
        if (bank.Objects.Count != music.Events.Count + music.Actions.Count + music.Tracks.Count + music.Nodes.Count)
            throw new InvalidDataException("Some HIRC objects were not fully resolved. Cannot exclude shared references.");

        var edits = new List<BankEdit>();
        AddPart(bank, preview.Main, edits, encodedSizes, preview.SingleFileLoop);
        if (preview.SingleFileLoop)
        {
            var part = preview.Main;
            var segment = music.Nodes.Single(n => n.Id == part.SegmentId);
            var playlist = music.Nodes.Single(n => n.Id == segment.ParentId);
            CheckParent(music, playlist);
            var rule = playlist.Rules.Single();
            var start = part.Proposed!.EntryMs;
            // Preserve the switch's incoming rule. Suppress pre-entry on the playlist transition only.
            if (start > 0)
                edits.Add(new(BankField.PlayPreEntry, playlist.Id, null, rule.PreEntryOffset, 1, 0));
        }
        if (preview.Intro != null)
        {
            AddPart(bank, preview.Intro, edits, encodedSizes);
            var pair = preview.Sequence ?? throw new InvalidDataException("Missing validated playlist sequence.");
            var playlist = music.Nodes.Single(n => n.Id == pair.PlaylistId);
            CheckParent(music, playlist);
            if (repeatFullSong)
            {
                foreach (var setting in new[] { pair.Group, pair.Intro, pair.Theme })
                {
                    var entry = playlist.Playlist.Single(p => p.ItemId == setting.ItemId);
                    edits.Add(new(BankField.PlaylistLoop, playlist.Id, entry.ItemId,
                        entry.Offset + PlaylistLoopOffset, entry.Loop, setting.ProposedLoop));
                }
            }
        }
        else if (repeatFullSong)
            throw new InvalidDataException("Full-song looping requires a validated intro/theme pair.");

        var hirc = bank.Chunks.Single(c => c.Tag == "HIRC");
        long previousEnd = hirc.PayloadOffset;
        var ordered = edits.OrderBy(e => e.Offset).ToArray();
        foreach (var edit in ordered)
        {
            var owner = bank.Objects.Single(o => o.IsMusic && o.ObjectId == edit.ObjectId);
            // HIRC object headers are type + length + ID. None of them may be rewritten.
            if (!double.IsFinite(edit.After) || edit.Offset < previousEnd ||
                edit.Offset < owner.Offset + 9 || edit.Offset + edit.Width > owner.Offset + 5 + owner.Size ||
                edit.Offset + edit.Width > hirc.PayloadOffset + hirc.Size)
                throw new InvalidDataException($"Invalid or overlapping field {edit.Field} at {edit.Offset}.");
            previousEnd = edit.Offset + edit.Width;
        }
        return ordered.Where(e => e.Before != e.After).ToArray();
    }

    private static void AddPart(BankReport bank, PartPreview part, List<BankEdit> edits,
        IReadOnlyDictionary<uint, uint>? encodedSizes, bool singleFileLoop = false)
    {
        var proposed = part.Proposed ?? throw new InvalidDataException(
            $"Cannot change source {part.SourceId}. {part.ProposalBlocked}");
        var music = bank.Music!;
        var segment = music.Nodes.Single(n => n.Id == part.SegmentId);
        var track = music.Tracks.Single(t => t.Id == part.TrackId);
        var clip = bank.Clips.Single(c => c.TrackId == track.Id);
        var timing = segment.Timing!;
        var marker = timing.Markers[^1];
        CheckParent(music, segment);
        if (singleFileLoop || part.NormalizePairClip)
        {
            var entry = timing.Markers[0];
            var start = proposed.EntryMs;
            // AkTrackSrcInfo stores play-at and signed trims immediately before duration.
            edits.Add(new(BankField.ClipPlayAtMs, part.TrackId, null, clip.Offset + 12, clip.PlayAtMs, 0));
            edits.Add(new(BankField.BeginTrimMs, part.TrackId, null, clip.Offset + 20, clip.BeginTrimMs, 0));
            edits.Add(new(BankField.EndTrimMs, part.TrackId, null, clip.Offset + 28, clip.EndTrimMs, 0));
            edits.Add(new(BankField.EntryPositionMs, segment.Id, entry.Id, entry.Offset + MarkerPositionOffset,
                entry.PositionMs, start));
        }
        if (track.Automations.Count != 0)
        {
            if (!part.NormalizePairClip && (!singleFileLoop || !IntroPlaylist.SupportedAutomation(track.Automations)))
                throw new InvalidDataException($"Track {track.Id} has clip automation. Choose a supported custom single-file loop.");
            // v145 fade envelopes use linear unity (1), volume automation uses zero for unity.
            // Flat curves keep the original shape records and interpolation codes in place.
            foreach (var curve in track.Automations)
            {
                for (int i = 0; i < curve.Points.Count; i++)
                {
                    var point = curve.Points[i];
                    float seconds = (float)(proposed.SourceDurationMs / 1000 * i / (curve.Points.Count - 1));
                    edits.Add(new(BankField.AutomationSeconds, track.Id, curve.Type, point.Offset, point.Seconds, seconds));
                    edits.Add(new(BankField.AutomationValue, track.Id, curve.Type, point.Offset + sizeof(float),
                        point.Value, curve.Type == 0 ? 0 : 1));
                }
            }
        }
        if (bank.Sources.Any(s => s.TrackId == track.Id && (s.StreamType == 1 ||
                s.PluginId is not (0x00040001 or 0x00010001))))
            throw new InvalidDataException($"Unsupported or prefetched track source on track {track.Id}.");
        if (bank.Clips.Count(c => c.SourceId == part.SourceId) != 1 ||
            bank.Sources.Count(s => s.TrackId == track.Id) != 1 ||
            music.Nodes.Count(n => n.Children.Contains(track.Id)) != 1 ||
            bank.Media.Any(m => m.MediaId == part.SourceId))
            throw new InvalidDataException($"Source {part.SourceId} is shared, embedded or prefetched. Only isolated loose sources are supported.");
        if (clip.SourceDurationMs <= 0 || part.ClipEndMs <= part.ClipStartMs ||
            timing.CueSpanMs is not > 0 || proposed.SourceDurationMs <= 0)
            throw new InvalidDataException($"Source {part.SourceId} has an empty original or proposed playback interval.");

        var source = bank.Sources.Single(s => s.TrackId == track.Id);
        if (encodedSizes != null && source.StreamType == 0 && source.InMemorySize != 0)
        {
            if (!encodedSizes.TryGetValue(source.SourceId, out uint size) || size == 0)
                throw new InvalidDataException($"Missing encoded size for source {source.SourceId}.");
            edits.Add(new(BankField.InMemoryMediaSize, track.Id, source.SourceId,
                source.Offset + MediaSizeOffset, source.InMemorySize, size));
        }
        edits.Add(new(BankField.ClipSourceDurationMs, track.Id, null, clip.Offset + ClipDurationOffset,
            clip.SourceDurationMs, proposed.SourceDurationMs));
        edits.Add(new(BankField.SegmentDurationMs, segment.Id, null, timing.DurationOffset,
            timing.DurationMs, proposed.SegmentDurationMs));
        edits.Add(new(BankField.ExitPositionMs, segment.Id, marker.Id, marker.Offset + MarkerPositionOffset,
            marker.PositionMs, proposed.ExitMs));
    }

    private static void CheckParent(MusicHierarchy music, MusicNode node)
    {
        var parents = music.Nodes.Where(n => n.Children.Contains(node.Id)).ToArray();
        var playlists = music.Nodes.SelectMany(n => n.Playlist).Count(i => i.SegmentId == node.Id);
        var choices = music.Nodes.SelectMany(n => n.Switch?.Choices ?? []).Count(c => c.TargetId == node.Id);
        var plays = music.Actions.Count(a => a.Kind == "Play" && a.TargetId == node.Id);
        if (parents.Length > 1 || (parents.Length == 0 && node.ParentId != 0) ||
            (parents.Length == 1 && (parents[0].Id != node.ParentId ||
                parents[0].Children.Count(id => id == node.Id) != 1)) ||
            playlists + choices + plays != 1)
            throw new InvalidDataException($"Music object {node.Id} has shared or inconsistent parent references.");
    }

    internal static void VerifyParsed(BankReport original, BankReport copy, IReadOnlyList<BankEdit> edits)
    {
        if (copy.HasErrors || copy.Version != original.Version || copy.BankId != original.BankId ||
            copy.FileSize != original.FileSize || !copy.Chunks.SequenceEqual(original.Chunks) ||
            !copy.Objects.SequenceEqual(original.Objects) || !copy.Diagnostics.SequenceEqual(original.Diagnostics) ||
            copy.Music == null || copy.Music.Routes.Count != original.Music!.Routes.Count)
            throw new InvalidDataException("Reparsed copy failed bank, HIRC or route validation.");

        foreach (var edit in edits)
        {
            if (edit.Field is BankField.AutomationSeconds or BankField.AutomationValue)
            {
                var track = copy.Music.Tracks.Single(t => t.Id == edit.ObjectId);
                var curve = track.Automations.Single(c => c.Type == edit.ItemId);
                int relative = edit.Field == BankField.AutomationSeconds ? 0 : sizeof(float);
                var point = curve.Points.Single(p => p.Offset + relative == edit.Offset);
                RequireField(edit, point.Offset + relative, relative == 0 ? point.Seconds : point.Value);
                continue;
            }
            if (edit.Field == BankField.InMemoryMediaSize)
            {
                var source = copy.Sources.Single(s => s.TrackId == edit.ObjectId && s.SourceId == edit.ItemId);
                RequireField(edit, source.Offset + MediaSizeOffset, source.InMemorySize);
                continue;
            }
            if (edit.Field is BankField.ClipSourceDurationMs or BankField.ClipPlayAtMs or BankField.BeginTrimMs or BankField.EndTrimMs)
            {
                var clip = copy.Clips.Single(c => c.TrackId == edit.ObjectId);
                var (offset, value) = edit.Field switch
                {
                    BankField.ClipPlayAtMs => (12, clip.PlayAtMs),
                    BankField.BeginTrimMs => (20, clip.BeginTrimMs),
                    BankField.EndTrimMs => (28, clip.EndTrimMs),
                    _ => (ClipDurationOffset, clip.SourceDurationMs)
                };
                RequireField(edit, clip.Offset + offset, value);
                continue;
            }
            var node = copy.Music.Nodes.Single(n => n.Id == edit.ObjectId);
            switch (edit.Field)
            {
                case BankField.SegmentDurationMs:
                    RequireField(edit, node.Timing!.DurationOffset, node.Timing.DurationMs);
                    break;
                case BankField.PlayPreEntry:
                    var rule = node.Rules.Single();
                    RequireField(edit, rule.PreEntryOffset, rule.PlayPreEntry ? 1 : 0);
                    break;
                case BankField.EntryPositionMs:
                case BankField.ExitPositionMs:
                    var marker = edit.Field == BankField.EntryPositionMs ? node.Timing!.Markers[0] : node.Timing!.Markers[^1];
                    if (marker.Id != edit.ItemId)
                        throw new InvalidDataException("Exit marker identity changed.");
                    RequireField(edit, marker.Offset + MarkerPositionOffset, marker.PositionMs);
                    break;
                case BankField.PlaylistLoop:
                    var item = node.Playlist.Single(i => i.ItemId == edit.ItemId);
                    RequireField(edit, item.Offset + PlaylistLoopOffset, item.Loop);
                    break;
            }
        }
    }

    private static void RequireField(BankEdit edit, long offset, double value)
    {
        if (offset != edit.Offset || value != edit.After)
            throw new InvalidDataException($"Reparse mismatch for {edit.Field} at byte {edit.Offset}.");
    }
}

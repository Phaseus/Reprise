namespace Reprise.Core;

internal sealed partial class BankParser
{
    private List<TransitionRule> ReadRules(Region body)
    {
        uint count = body.UInt32();
        // Two counts and 48 bytes of source/destination settings, excluding both ID lists.
        CheckCount(body, count, 56, "transition rule");
        var rules = new List<TransitionRule>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            var sources = ReadIds(body, body.UInt32(), "transition source");
            var destinations = ReadIds(body, body.UInt32(), "transition destination");
            rules.Add(new(offset, sources, destinations, ReadFade(body), body.UInt32(), body.UInt32(),
                body.Flag(), ReadFade(body), body.UInt32(), body.UInt32(), body.UInt16(), body.UInt16(),
                body.Flag(), body.Flag()) { PreEntryOffset = Position - 2 });
            if (body.Flag())
                throw new UnsupportedMusicLayout("Dedicated transition segments are unsupported.");
        }
        return rules;
    }

    private static Fade ReadFade(Region body) => new(body.Int32(), body.UInt32(), body.Int32());

    private List<PlaylistItem> ReadPlaylist(Region body)
    {
        uint count = body.UInt32();
        CheckCount(body, count, 30, "playlist item");
        var items = new List<PlaylistItem>();
        // Preorder encoding. Track unfilled slots instead of recursing on untrusted nesting.
        long pending = count == 0 ? 0 : 1;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            uint segment = body.UInt32();
            uint item = body.UInt32();
            uint children = body.UInt32();
            if (pending == 0 || (children > 0 && segment != 0))
                throw new InvalidDataException("Invalid playlist tree or non-leaf segment.");
            pending = pending - 1 + children;
            if (pending > count - i - 1)
                throw new InvalidDataException("Playlist child count exceeds remaining items.");
            items.Add(new(segment, item, children, body.Int32(), body.Int16(), body.Int16(), body.Int16(),
                body.UInt32(), body.UInt16(), body.Flag(), body.Flag(), offset));
        }
        return items;
    }

    private SwitchTree ReadSwitch(Region body)
    {
        bool resume = body.Flag();
        uint depth = body.UInt32();
        if (depth != 1)
            throw new UnsupportedMusicLayout($"Unsupported switch decision depth {depth}.");
        uint group = body.UInt32();
        byte groupType = body.Byte();
        uint size = body.UInt32();
        byte mode = body.Byte();
        var tree = body.Child(size);

        // One 12-byte root followed by a contiguous range of 12-byte leaves.
        tree.UInt32(); // root key
        ushort index = tree.UInt16();
        ushort count = tree.UInt16();
        tree.UInt16(); // root weight
        tree.UInt16(); // root probability
        if (index != 1 || tree.Remaining != count * 12L)
            throw new InvalidDataException("Switch child index or count does not match the tree bounds.");
        CheckCount(tree, count, 12, "switch choice");
        var choices = new List<SwitchChoice>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = Position;
            choices.Add(new(tree.UInt32(), tree.UInt32(), tree.UInt16(), tree.UInt16(), offset));
        }
        return new(resume, group, groupType, mode, choices);
    }
}

namespace Reprise.Core.Tests;

public class TracklistTests
{
    [Fact]
    public void TracklistFormatsPreserveOrderAndOnlyIncludeRequestedIds()
    {
        TracklistEntry[] entries = [new("Round One!", "Song A", 21, 20), new("Arena", "Song B", 35, null)];
        Assert.Equal($"Round One! → Song A{Environment.NewLine}Arena → Song B",
            Tracklist.Format(entries, TracklistFormat.Plain, false));
        Assert.Equal("- **Round One!** (WEM 20 + 21) → Song A",
            Tracklist.Format(entries.Take(1), TracklistFormat.Markdown, true));
        Assert.Equal("• Arena (WEM 35) → **Song B**", Tracklist.Format(entries.Skip(1), TracklistFormat.Discord, true));
    }

    [Fact]
    public void EscapeChatMarkupAndRejectPathsInPrivateProjects()
    {
        var text = Tracklist.Format([new("A\nB", "@everyone _title_ <@123>", 1, null)], TracklistFormat.Discord, false);
        Assert.DoesNotContain("@everyone", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<@123>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text);
        Assert.Contains(@"\_title\_", text);
        foreach (string invalid in new[] { @"C:\Private\file", "/home/private/file", "C:/Private/file", "A\nB" })
            Assert.Throws<InvalidDataException>(() => ModProject.ValidateSet(
                [new SongEdit(1, null, "audio.wav", 0, [], false, default) { TrackTitle = invalid }]));
    }

    [Fact]
    public async Task SavesUnicodeAndProtectsExistingFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(root.FullName, "Titles.md");
            await Tracklist.SaveAsync(path, "Music → 音楽");
            await Assert.ThrowsAsync<IOException>(() => Tracklist.SaveAsync(path, "changed"));
            await Assert.ThrowsAsync<IOException>(() => Tracklist.SaveAsync(path + ".pak", "bad"));
            Assert.Equal("Music → 音楽", File.ReadAllText(path));
            Assert.Single(root.GetFiles());
        }
        finally { root.Delete(true); }
    }
}

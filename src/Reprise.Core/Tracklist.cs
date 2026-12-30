using System.Text;

namespace Reprise.Core;

public enum TracklistFormat { Plain, Markdown, Discord }

public sealed record TracklistEntry(string Original, string Replacement, uint Id, uint? IntroId);

/// <summary>Formats public song labels without accessing local file or project paths.</summary>
public static class Tracklist
{
    public static bool IsTitle(string value) => value.Length <= 255 && !value.Any(char.IsControl) &&
        !value.Contains('\\') && !value.TrimStart().StartsWith('/') && !value.Contains(":/");

    public static async Task SaveAsync(string path, string text)
    {
        path = Path.GetFullPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".md" or ".txt") || Path.GetFileName(path).Contains(':'))
            throw new IOException("Choose a new .md or .txt file.");
        SoundBankWriter.CheckNewDestination(path);
        GameFolders.CreateOutputDirectory(Path.GetDirectoryName(path)!);
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
            }
            if (await File.ReadAllTextAsync(temp) != text) throw new IOException("Tracklist verification failed.");
            File.Move(temp, path);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    public static string Format(IEnumerable<TracklistEntry> entries, TracklistFormat format, bool includeIds)
    {
        string Label(string value)
        {
            var line = new StringBuilder();
            foreach (char ch in value.Trim())
            {
                if (char.IsControl(ch)) { line.Append(' '); continue; }
                if (format != TracklistFormat.Plain && "\\*_~`[]<>|".Contains(ch)) line.Append('\\');
                line.Append(ch);
                if (format == TracklistFormat.Discord && ch == '@') line.Append('\u200B');
            }
            return line.ToString();
        }

        var lines = new List<string>();
        foreach (var entry in entries)
        {
            string original = Label(entry.Original);
            string replacement = Label(entry.Replacement);
            string ids = !includeIds ? "" : entry.IntroId is uint intro
                ? $" (WEM {intro} + {entry.Id})" : $" (WEM {entry.Id})";
            lines.Add(format switch
            {
                TracklistFormat.Plain => $"{original}{ids} → {replacement}",
                TracklistFormat.Markdown => $"- **{original}**{ids} → {replacement}",
                TracklistFormat.Discord => $"• {original}{ids} → **{replacement}**",
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            });
        }
        return string.Join(Environment.NewLine, lines);
    }
}

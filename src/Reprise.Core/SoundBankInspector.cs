using System.Runtime.CompilerServices;

namespace Reprise.Core;

public static class SoundBankInspector
{
    /// <summary>Inspect one file of any extension or recursively discover .bnk files.
    /// Reports are yielded one at a time, including failed files.</summary>
    public static async IAsyncEnumerable<BankReport> InspectAsync(string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, bool includeMusic = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
        {
            yield return await Task.Run(() => InspectFile(path, cancellationToken, includeMusic), cancellationToken);
            yield break;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        bool found = false;
        foreach (string file in Directory.EnumerateFiles(path, "*.bnk", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            found = true;
            yield return await Task.Run(() => InspectFile(file, cancellationToken, includeMusic), cancellationToken);
        }

        if (!found)
        {
            var empty = new BankReport(path);
            empty.Diagnostics.Add(new(Severity.Error, "No .bnk files found in this directory.", null, null));
            yield return empty;
        }
    }

    public static BankReport InspectFile(string path, CancellationToken cancellationToken = default,
        bool includeMusic = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = new BankReport(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            report.FileSize = stream.Length;
            using var reader = new BinaryReader(stream);
            new BankParser(reader, report, cancellationToken).Parse(includeMusic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            report.Diagnostics.Add(new(Severity.Error, ex.Message, null, null));
        }
        return report;
    }
}

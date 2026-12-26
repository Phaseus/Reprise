using System.Globalization;
using System.Runtime.CompilerServices;

namespace Reprise.Core;

/// <summary>Sample positions count frames per channel. The end is exclusive.</summary>
public sealed record WemLoop(long StartSample, long EndSampleExclusive);

public sealed record WemMetadata(string Codec, ushort FormatTag, ushort Channels, uint SampleRateHz,
    long SampleCount, long DataOffset, uint DataSize, WemLoop? Loop)
{
    public double DurationMs => SampleCount * 1000.0 / SampleRateHz;
}

/// <summary>Offset and diagnostics are absolute within Path, including for embedded media.</summary>
public sealed record WemReport(string Path, uint? MediaId, long Offset, long? Size,
    WemMetadata? Metadata, Diagnostic? Diagnostic)
{
    public bool HasErrors => Diagnostic?.Severity == Severity.Error;
}

public static class WemInspector
{
    public static async IAsyncEnumerable<WemReport> InspectAsync(string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
        {
            yield return await Task.Run(() => InspectFile(path, cancellationToken), cancellationToken);
            yield break;
        }

        bool found = false;
        foreach (var file in Discover(path, cancellationToken))
        {
            found = true;
            yield return await Task.Run(() => InspectFile(file, cancellationToken), cancellationToken);
        }
        if (!found)
            yield return new(path, null, 0, null, null,
                new(Severity.Error, "No .wem files found in this directory.", null, null));
    }

    internal static IEnumerable<string> Discover(string root, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var file in Directory.EnumerateFiles(root, "*.wem", options))
        {
            token.ThrowIfCancellationRequested();
            yield return file;
        }
    }

    internal static uint? NumericId(string path) =>
        uint.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
            CultureInfo.InvariantCulture, out uint id) ? id : null;

    public static WemReport InspectFile(string path, CancellationToken cancellationToken = default) =>
        InspectRange(path, NumericId(path), 0, null, cancellationToken);

    internal static WemReport InspectRange(string path, uint? id, long offset, long? size, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            size ??= stream.Length;
            if (offset < 0 || size < 0 || size > stream.Length - offset)
                return new(path, id, offset, size, null,
                    new(Severity.Error, "WEM range exceeds the file bounds.", "RIFF", offset));

            stream.Position = offset;
            using var reader = new BinaryReader(stream);
            var parser = new WemParser(reader, offset + size.Value, token);
            try
            {
                return new(path, id, offset, size, parser.Parse(), null);
            }
            catch (InvalidDataException ex)
            {
                return new(path, id, offset, size, null,
                    new(Severity.Error, ex.Message, parser.Chunk, parser.ChunkOffset));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return new(path, id, offset, size, null, new(Severity.Error, ex.Message, null, offset));
        }
    }
}

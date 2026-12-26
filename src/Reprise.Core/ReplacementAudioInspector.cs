using System.Runtime.CompilerServices;

namespace Reprise.Core;

/// <summary>Frame counts are per channel. TimingBasis identifies which metadata supplied the count.</summary>
public sealed record ReplacementMetadata(string Codec, int Channels, int SampleRateHz, long SampleCount,
    string TimingBasis, int? BitsPerSample = null)
{
    public double DurationMs => SampleCount * 1000.0 / SampleRateHz;
}

public sealed record ReplacementReport(string Path, long? FileSize, ReplacementMetadata? Metadata, Diagnostic? Diagnostic)
{
    public bool HasErrors => Diagnostic != null;
}

public static class ReplacementAudioInspector
{
    /// <summary>Inspect a single file or recursively discover common replacement audio files.</summary>
    public static async IAsyncEnumerable<ReplacementReport> InspectAsync(string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
        {
            yield return await Task.Run(() => InspectFile(path, cancellationToken), cancellationToken);
            yield break;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        bool found = false;
        foreach (string file in Directory.EnumerateFiles(path, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(file).ToLowerInvariant() is not (".mp3" or ".ogg" or ".wav"))
                continue;
            found = true;
            yield return await Task.Run(() => InspectFile(file, cancellationToken), cancellationToken);
        }
        if (!found)
            yield return new(path, null, null, new(Severity.Error, "No MP3, OGG or WAV files found.", null, null));
    }

    public static ReplacementReport InspectFile(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long? length = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = stream.Length;
            using var reader = new BinaryReader(stream);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                var info = extension switch
                {
                    ".wav" => WaveMetadata.Read(reader, cancellationToken),
                    ".ogg" => OggMetadata.Read(reader, cancellationToken),
                    ".mp3" => Mp3Metadata.Read(reader, cancellationToken),
                    _ => throw new InvalidDataException("Select an MP3, Ogg Vorbis or WAV file.")
                };
                return new(path, length, info, null);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                string message = ex is EndOfStreamException ? "Truncated audio structure." : ex.Message;
                return new(path, length, null, new(Severity.Error, message, extension, stream.Position));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return new(path, length, null, new(Severity.Error, ex.Message, null, null));
        }
    }
}

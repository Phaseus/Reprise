using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reprise.Core;

/// <summary>Whole-file integrated loudness in LUFS and replacement true peak in dBTP, before edits.</summary>
public sealed record VolumeMatch(
    [property: JsonRequired] decimal OriginalLufs,
    [property: JsonRequired] decimal ReplacementLufs,
    [property: JsonRequired] decimal ReplacementPeakDb)
{
    private const decimal PeakCeilingDb = -1;
    private const decimal MaxBoostDb = 24;

    [JsonIgnore]
    public decimal GainDb => Math.Min(OriginalLufs - ReplacementLufs,
        Math.Min(MaxBoostDb, PeakCeilingDb - ReplacementPeakDb));

    [JsonIgnore]
    public bool Limited => GainDb < OriginalLufs - ReplacementLufs;

    internal double LinearGain
    {
        get
        {
            Validate();
            return Math.Pow(10, (double)GainDb / 20);
        }
    }

    internal void Validate()
    {
        if (OriginalLufs is < -70 or > 20 || ReplacementLufs is < -70 or > 20 || ReplacementPeakDb is < -100 or > 20)
            throw new InvalidDataException("Invalid loudness measurement. Measure the original and replacement again.");
    }

    /// <summary>Measure raw, unmodified PCM. Only the input statistics are used, never FFmpeg's processed output.</summary>
    public static async Task<VolumeMatch> MeasureAsync(PreviewAudio original, PreviewAudio replacement,
        string ffmpeg, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(ffmpeg)) throw new IOException("Choose FFmpeg in Game settings to match volume.");
        var work = Directory.CreateTempSubdirectory("Reprise-Volume-");
        try
        {
            async Task<(decimal Loudness, decimal Peak)> Measure(PreviewAudio audio, string name)
            {
                if (audio.Frames < audio.Rate * 0.4)
                    throw new InvalidDataException($"The {name} must be at least 400 ms long to measure loudness.");
                // Only one bounded preview is staged at a time. A fixed relative input
                // name also keeps paths out of the diagnostic text parsed below.
                string input = Path.Combine(work.FullName, "input.pcm");
                await File.WriteAllBytesAsync(input, audio.Pcm, token);
                string log = await AudioConversionTools.RunAsync(ffmpeg, work.FullName,
                    ["-hide_banner", "-nostdin", "-nostats", "-v", "info", "-xerror", "-protocol_whitelist", "file",
                     "-f", "s16le", "-ar", audio.Rate.ToString(CultureInfo.InvariantCulture),
                     "-ac", audio.Channels.ToString(CultureInfo.InvariantCulture), "-i", "input.pcm",
                     "-af", "loudnorm=print_format=json:dual_mono=true", "-f", "null", "-"], token);
                return ReadMeasurement(log, name);
            }
            var target = await Measure(original, "original");
            var source = await Measure(replacement, "replacement");
            var result = new VolumeMatch(target.Loudness, source.Loudness, source.Peak);
            result.Validate();
            return result;
        }
        finally { work.Delete(true); }
    }

    internal static (decimal Loudness, decimal Peak) ReadMeasurement(string log, string source)
    {
        const string error = "FFmpeg did not return valid loudness measurements. Check that it includes the loudnorm filter.";
        int first = log.IndexOf('{'), last = log.LastIndexOf('}');
        if (first < 0 || last <= first) throw new InvalidDataException(error);
        try
        {
            using var report = JsonDocument.Parse(log[first..(last + 1)]);
            decimal Read(string key)
            {
                if (!report.RootElement.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException(error);
                if (!decimal.TryParse(field.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    throw new InvalidDataException($"The {source} is silent or too quiet to measure reliably.");
                return value;
            }
            return (Read("input_i"), Read("input_tp"));
        }
        catch (JsonException ex) { throw new InvalidDataException(error, ex); }
    }
}

using System.Security.Cryptography;

namespace Reprise.Core;

public sealed record ConversionRequest(string BankPath, uint SourceId, string ReplacementPath, string OutputDirectory,
    string FfmpegPath, string EncoderPath, uint? IntroId = null, bool RepeatFullSong = false, string? MediaRoot = null,
    LoopRegion? CustomLoop = null, AudioFades Fades = default, WemEncoder Encoder = WemEncoder.Wav2Wem,
    VolumeMatch? VolumeMatch = null);

/// <summary>Half-open interval in the resampled PCM, with the corresponding encoded media.</summary>
public sealed record ConvertedPart(uint SourceId, long StartFrame, long EndFrameExclusive, string Path,
    uint Size, string Sha256, WemMetadata Metadata);

public sealed record ConversionReport(string OutputDirectory, ReplacementMetadata Input, ReplacementMetadata Pcm,
    string FormatBasis, IReadOnlyList<ConvertedPart> Parts, BankPatchReport Bank);

/// <summary>Creates an isolated v145 bank and matching loose Vorbis media for offline testing.</summary>
public static class ReplacementConverter
{
    public static Task<ConversionReport> ConvertAsync(ConversionRequest request, CancellationToken token = default) =>
        ConvertAsync(request, new AudioConversionTools(request.FfmpegPath, request.EncoderPath, request.Encoder), token);

    internal static async Task<ConversionReport> ConvertAsync(ConversionRequest request,
        IAudioConversionTools tools, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        request.Fades.Validate();
        double gain = request.VolumeMatch?.LinearGain ?? 1;
        if (request.SourceId == 0 || request.IntroId == 0 || request.SourceId == request.IntroId ||
            request.RepeatFullSong && request.IntroId == null)
            throw new ArgumentException("Use distinct nonzero source IDs. Full-song looping requires an intro ID.");
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputDirectory));
        string bankPath = Path.GetFullPath(request.BankPath);
        string audioPath = Path.GetFullPath(request.ReplacementPath);
        if (!Path.GetExtension(bankPath).Equals(".bnk", StringComparison.OrdinalIgnoreCase) || Directory.Exists(bankPath) ||
            Directory.Exists(audioPath) || Path.GetFileName(bankPath).Contains(':'))
            throw new ArgumentException("Choose a single .bnk file and a replacement audio file.");
        string folder = Path.GetFileName(output);
        if (folder.Contains(':') || folder.Length == 0 || folder.EndsWith('.') || folder.EndsWith(' '))
            throw new ArgumentException("Choose a new output directory.");
        SoundBankWriter.CheckNewDestination(output);
        for (var parent = new DirectoryInfo(output); parent != null; parent = parent.Parent)
            if (parent.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a conversion folder outside the game's Paks directory.");
        await using var source = new FileStream(bankPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var audioLock = new FileStream(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var (bank, audio) = await SoundBankWriter.ReadInputsAsync(bankPath, audioPath, request.MediaRoot, token);
        var input = audio.Metadata!;
        var loop = request.CustomLoop;
        if (loop != null)
        {
            if (loop.Mode != RepeatMode.Continuous || loop.End < 2 ||
                (request.IntroId == null ? !IntroPlaylist.Supports(bank, request.SourceId) :
                    request.RepeatFullSong != (loop.ReturnFrame == 0)))
                throw new ArgumentException("Choose Continuous and a supported playlist with matching repeat settings.");
            loop.Validate(checked((int)input.SampleCount));
        }
        var (planned, plannedSplit) = ApplyLoop(input, input, loop, request.IntroId != null);
        var plan = ReplacementSimulator.Preview(bank, request.SourceId, request.IntroId,
            audio with { Metadata = planned }, plannedSplit);
        // Refuse unsupported routes before invoking either external process.
        BankPatchPlan.Create(bank, plan, request.RepeatFullSong);
        var (rate, channels, basis) = SelectFormat(bank, Parts(plan), input);
        if (request.Encoder == WemEncoder.NativeVorbis)
            NativeVorbisWriter.CheckFormat(rate, channels);
        long expected = ConversionPcm.ExpectedFrames(input, rate, channels);

        string staging = Path.Combine(Path.GetDirectoryName(output)!, $".reprise-{Guid.NewGuid():N}.tmp");
        string work = Path.Combine(staging, "work");
        if (Directory.Exists(staging))
            throw new IOException("Temporary directory already exists.");
        Directory.CreateDirectory(staging);
        bool published = false;
        try
        {
            Directory.CreateDirectory(work);
            string raw = Path.Combine(work, "decoded.pcm");
            // Leave headroom to detect an overlong decode rather than truncating it to the intended length.
            await tools.DecodeAsync(audioPath, raw, rate, channels, (expected + 4096) * channels * sizeof(short), token);
            token.ThrowIfCancellationRequested();
            var pcm = ConversionPcm.Measure(new FileInfo(raw).Length, rate, channels, expected,
                input.SampleRateHz != rate);
            (pcm, long? split) = ApplyLoop(input, pcm, loop, request.IntroId != null);
            var measured = audio with { Metadata = pcm };
            var preview = ReplacementSimulator.Preview(bank, request.SourceId, request.IntroId, measured, split);
            BankPatchPlan.Create(bank, preview, request.RepeatFullSong);
            var parts = Parts(preview);
            var waves = new List<string>();
            await using (var decoded = File.OpenRead(raw))
            {
                var crossfade = await LoopCrossfade.FromDecodedAsync(decoded, pcm, loop, split, token);
                foreach (var part in parts)
                    waves.Add(await ConversionPcm.WritePartAsync(decoded, work, pcm, part, token, request.Fades, gain, crossfade));
                if (decoded.Position != pcm.SampleCount * pcm.Channels * sizeof(short))
                    throw new InvalidDataException("PCM frames remain after the final part.");
            }

            string encoded = Path.Combine(work, "encoded");
            await tools.EncodeAsync(work, waves.ToArray(), encoded, token);
            var results = new List<ConvertedPart>();
            foreach (var part in parts)
                results.Add(await ValidatePartAsync(part, pcm, encoded, staging, output, token));

            string bankName = Path.GetFileName(bankPath);
            string stagedBank = Path.Combine(staging, bankName);
            var patch = new BankPatchRequest(bankPath, request.SourceId, audioPath, stagedBank,
                request.IntroId, request.RepeatFullSong, request.MediaRoot);
            var report = await SoundBankWriter.WriteAsync(patch, source, bank, measured, stagedBank,
                results.ToDictionary(p => p.SourceId, p => p.Size), token, split);
            Directory.Delete(work, recursive: true);
            var verified = await MediaInspector.InspectAsync(stagedBank, staging, token).SingleAsync(token);
            if (verified.HasErrors || verified.MediaAnalysis == null ||
                results.Any(p => verified.MediaAnalysis.Comparisons.Count(c =>
                    c.SourceId == p.SourceId && c.Status == MediaStatus.Matched) != 1))
                throw new InvalidDataException("The generated bank and WEM files failed their final media comparison.");

            token.ThrowIfCancellationRequested();
            Directory.Move(staging, output);
            published = true;
            return new(output, input, pcm, basis, results, report with { OutputPath = Path.Combine(output, bankName) });
        }
        finally
        {
            if (!published && Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    // A and B are source frames. Round absolute boundaries once, keeping the measured resampler tail at EOF.
    private static (ReplacementMetadata Audio, long? Split) ApplyLoop(ReplacementMetadata input,
        ReplacementMetadata decoded, LoopRegion? loop, bool paired)
    {
        if (loop == null) return (decoded, null);
        long Scale(int frame) => (long)Math.Round((decimal)frame * decoded.SampleRateHz / input.SampleRateHz,
            MidpointRounding.AwayFromZero);
        long end = loop.End == input.SampleCount ? decoded.SampleCount : Scale(loop.End);
        // A zero start repeats the whole playlist. Both physical media still need nonempty ranges.
        long split = paired && loop.Start == 0 ? end / 2 : Scale(paired ? loop.Start : loop.ReturnFrame);
        if (split == 0 && (paired || loop.ReturnFrame > 0) || split >= end || end > decoded.SampleCount)
            throw new InvalidDataException("The selected interval is too short at the output sample rate.");
        return (decoded with { SampleCount = end, TimingBasis = "Custom loop ending at B (exclusive)" }, split);
    }

    private static PartPreview[] Parts(SimulationReport plan) =>
        plan.Intro is { } intro ? [intro, plan.Main!] : [plan.Main!];

    private static (int Rate, int Channels, string Basis) SelectFormat(BankReport bank, PartPreview[] parts,
        ReplacementMetadata input)
    {
        WemMetadata? reference = null;
        uint referenceId = 0;
        foreach (var part in parts)
        {
            var source = bank.Sources.Single(s => s.SourceId == part.SourceId);
            if (source.PluginId != 0x00040001)
                throw new InvalidDataException($"Source {part.SourceId} requires a non-Vorbis encoder.");
            if (part.OriginalMedia is not { } original)
                continue;
            if (original.Loop != null)
                throw new InvalidDataException($"Source {part.SourceId} has an unsupported sample loop.");
            if (reference != null && (reference.SampleRateHz != original.SampleRateHz ||
                reference.Channels != original.Channels))
                throw new InvalidDataException("The pair requires different audio formats. A single split is unsafe.");
            reference = original;
            referenceId = part.SourceId;
        }
        if (reference == null)
            return (input.SampleRateHz, input.Channels, "No original WEM matched. Using the replacement format.");
        if (reference.SampleRateHz > int.MaxValue)
            throw new InvalidDataException("Unsupported original sample rate.");
        return ((int)reference.SampleRateHz, reference.Channels, $"Using source {referenceId} for the entire conversion.");
    }

    private static async Task<ConvertedPart> ValidatePartAsync(PartPreview part, ReplacementMetadata pcm,
        string encoded, string staging, string output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = $"{part.SourceId}.wem";
        string path = Path.Combine(staging, name);
        string generated = Path.Combine(encoded, "Windows", name);
        if (!File.Exists(generated))
            throw new InvalidDataException($"The encoder did not produce Windows/{name}. Check the encoder version and settings.");
        File.Move(generated, path);
        var report = WemInspector.InspectFile(path, token);
        long frames = part.EndSampleExclusive - part.StartSample;
        if (report.Metadata is not { FormatTag: 0xFFFF, Loop: null } metadata ||
            report.Size is not (> 0 and <= uint.MaxValue) || metadata.SampleRateHz != pcm.SampleRateHz ||
            metadata.Channels != pcm.Channels || metadata.SampleCount != frames)
            throw new InvalidDataException($"Invalid {name}. Expected Vorbis, {pcm.Channels} channels, " +
                $"{pcm.SampleRateHz} Hz, {frames} frames and no sample loop. {report.Diagnostic?.Message ?? report.Metadata?.ToString()}");
        await using var file = File.OpenRead(path);
        string digest = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        return new(part.SourceId, part.StartSample, part.EndSampleExclusive, Path.Combine(output, name),
            (uint)report.Size.Value, digest, metadata);
    }
}

using System.Security.Cryptography;
using static Reprise.Core.Tests.MusicFixture;
using static Reprise.Core.Tests.WemFixture;

namespace Reprise.Core.Tests;

public sealed class ConversionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Conversion-");
    private readonly ConversionRequest request;
    private readonly SyntheticTools tools = new();

    public ConversionTests()
    {
        request = new(Path.Combine(root.FullName, "mus.bnk"), 58, Path.Combine(root.FullName, "song.wav"),
            Path.Combine(root.FullName, "set"), "unused", "unused", IntroId: 57);
        File.WriteAllBytes(request.BankPath, Pair(streamType: 0, memorySize: 123456));
        File.WriteAllBytes(request.ReplacementPath, Pcm(length: 48000 * 4));
    }

    public void Dispose() => root.Delete(recursive: true);

    private Task<ConversionReport> ConvertSet(ConversionRequest? settings = null, CancellationToken token = default) =>
        ReplacementConverter.ConvertAsync(settings ?? request, tools, token);

    // Synthetic WEMs test metadata and inventory. A separate integration check exercises real codecs.
    private sealed class SyntheticTools : IAudioConversionTools
    {
        internal int FrameDelta;
        internal bool Partial;
        internal string? Fault;
        internal CancellationTokenSource? Cancel;
        internal byte[]? Decoded;
        internal readonly List<byte> Combined = [];

        public Task DecodeAsync(string input, string pcm, int rate, int channels, long byteLimit, CancellationToken token)
        {
            Decoded = new byte[(rate + FrameDelta) * channels * 2 + (Partial ? 1 : 0)];
            new Random(62).NextBytes(Decoded);
            return File.WriteAllBytesAsync(pcm, Decoded, token);
        }

        public Task EncodeAsync(string work, string[] waves, string output, CancellationToken token)
        {
            var directory = Directory.CreateDirectory(Path.Combine(output, "Windows"));
            foreach (string wave in waves)
            {
                var info = ReplacementAudioInspector.InspectFile(wave).Metadata!;
                Combined.AddRange(File.ReadAllBytes(wave)[44..]);
                bool main = Path.GetFileName(wave) == "58.wav";
                var fault = main ? Fault : null;
                int frames = (int)info.SampleCount;
                byte[] fmt = Format(frames + (fault == "duration" ? 1 : 0),
                    (uint)info.SampleRateHz + (fault == "rate" ? 1u : 0u),
                    fault == "channels" ? (ushort)1 : (ushort)info.Channels);
                byte[] encoded = fault switch
                {
                    "codec" => Pcm(length: frames * 4),
                    "loop" => Riff(fmt, Sampler(0, 1), Data()),
                    "truncated" => Riff(fmt, Data())[..^1],
                    "failed" => throw new IOException("Conversion failed"),
                    _ => Riff(fmt, Data())
                };
                if (fault != "missing")
                    File.WriteAllBytes(Path.Combine(directory.FullName, Path.GetFileNameWithoutExtension(wave) + ".wem"), encoded);
                Cancel?.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportReassemblesPcmAndMatchesBankWithoutChangingInputs(bool repeat)
    {
        byte[] bank = File.ReadAllBytes(request.BankPath);
        byte[] song = File.ReadAllBytes(request.ReplacementPath);
        var result = await ConvertSet(request with { RepeatFullSong = repeat });
        Assert.Equal(bank, File.ReadAllBytes(request.BankPath));
        Assert.Equal(song, File.ReadAllBytes(request.ReplacementPath));
        Assert.Equal(tools.Decoded!, tools.Combined.ToArray());
        Assert.Equal(4806, result.Bank.SplitSample);
        Assert.Equal(new long[] { 0, 4806 }, result.Parts.Select(p => p.StartFrame));
        Assert.Equal(new long[] { 4806, 48000 }, result.Parts.Select(p => p.EndFrameExclusive));
        Assert.Equal(3, Directory.GetFiles(request.OutputDirectory).Length);
        Assert.Empty(Directory.GetDirectories(request.OutputDirectory));
        Assert.Single(root.GetDirectories());
        var copy = File.ReadAllBytes(result.Bank.OutputPath!);
        Assert.Equal(bank.Length, copy.Length);
        Assert.Equal(result.Bank.ExpectedSha256, Convert.ToHexString(SHA256.HashData(copy)));
        Assert.Equal(repeat ? 2 : 0, result.Bank.Edits.Count(e => e.Field == BankField.PlaylistLoop));
        Assert.Equal(2, result.Bank.Edits.Count(e => e.Field == BankField.InMemoryMediaSize));
        var parsed = await MediaInspector.InspectAsync(result.Bank.OutputPath!).SingleAsync();
        Assert.Equal(2, parsed.MediaAnalysis!.MatchedRoutes);
        foreach (var part in result.Parts)
        {
            byte[] file = File.ReadAllBytes(part.Path);
            Assert.Equal(file.Length, (long)part.Size);
            Assert.Equal(part.Sha256, Convert.ToHexString(SHA256.HashData(file)));
            var source = parsed.Sources.Single(s => s.SourceId == part.SourceId);
            Assert.Equal(part.Size, source.InMemorySize);
            Assert.Equal(part.Size, BitConverter.ToUInt32(copy, checked((int)source.Offset + 9)));
        }
        for (int i = 0; i < bank.Length; i++)
            if (bank[i] != copy[i])
                Assert.Contains(result.Bank.Edits, e => i >= e.Offset && i < e.Offset + e.Width);
        await Assert.ThrowsAsync<IOException>(() => ConvertSet());
        Assert.Equal(copy, File.ReadAllBytes(result.Bank.OutputPath!));
    }

    [Theory]
    [InlineData(12000, 36000, 12000)]
    [InlineData(0, 36000, 18000)]
    [InlineData(1200, 3600, 1200)]
    public async Task CustomLoopExportsOnlyThroughBAndVerifiesPackage(int a, int b, int split)
    {
        byte[] original = File.ReadAllBytes(request.ReplacementPath);
        var result = await ConvertSet(request with
        {
            CustomLoop = new("Custom", a, b, RepeatMode.Continuous), RepeatFullSong = a == 0
        });
        Assert.Equal(original, File.ReadAllBytes(request.ReplacementPath));
        Assert.Equal(tools.Decoded![..(b * 4)], tools.Combined.ToArray());
        Assert.Equal(split, result.Bank.SplitSample);
        Assert.Equal(b - split, result.Parts[1].Metadata.SampleCount);
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(request.BankPath)));
        string output = Path.Combine(root.FullName, "override.pak");
        Task<PackageReport> Package(ConversionReport report) => OmegaStrikersPackage.CreateAsync(
            request.OutputDirectory, request.BankPath, output, hash, default, report);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Package(result with { Bank = result.Bank with { SplitSample = split + 1 } }));
        Assert.False(File.Exists(output));
        var package = await Package(result);
        Assert.Equal(a == 0, package.RepeatFullSong);
        Assert.Equal(split / 48d, package.IntroMs);
        Assert.Equal((b - split) / 48d, package.MainMs);
    }

    [Fact]
    public async Task CustomLoopScalesSourcePositionsToEncodedRate()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4005, 40000, 1), Data()));
        var result = await ConvertSet(request with { CustomLoop = new("Custom", 12001, 24001, RepeatMode.Continuous) });
        Assert.Equal(10001, result.Bank.SplitSample);
        Assert.Equal(20001, result.Pcm.SampleCount);
    }

    [Fact]
    public async Task RejectsInvalidCustomLoopBeforeDecoding()
    {
        var custom = request with { CustomLoop = new("Custom", 100, 200, RepeatMode.Continuous) };
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { IntroId = null }));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { RepeatFullSong = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertSet(custom with { CustomLoop = new("Custom", 100, 200, RepeatMode.RepeatOnce) }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ConvertSet(custom with { CustomLoop = new("Custom", 200, 100, RepeatMode.Continuous) }));
        Assert.Null(tools.Decoded);
        Assert.False(Directory.Exists(request.OutputDirectory));
    }

    [Fact]
    public async Task UsesKnownIntroFormatAndActualResamplerTail()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4005, 40000, 1), Data()));
        tools.FrameDelta = 1;
        var result = await ConvertSet();
        Assert.Equal(40000, result.Pcm.SampleRateHz);
        Assert.Equal(1, result.Pcm.Channels);
        Assert.Equal(4005, result.Bank.SplitSample);
        Assert.Equal(40001, result.Pcm.SampleCount);
        Assert.Equal(35996, result.Parts[1].Metadata.SampleCount);
        Assert.Equal(tools.Decoded!, tools.Combined.ToArray());
        Assert.DoesNotContain(result.Bank.Edits, e => e.Field == BankField.InMemoryMediaSize);
    }

    [Fact]
    public async Task SingleSourcePreservesZeroSizeAndUsesAllFrames()
    {
        File.WriteAllBytes(request.BankPath, Pair(streamType: 0));
        var result = await ConvertSet(request with { IntroId = null });
        Assert.Null(result.Bank.SplitSample);
        Assert.Equal(48000, Assert.Single(result.Parts).Metadata.SampleCount);
        Assert.DoesNotContain(result.Bank.Edits, e => e.Field == BankField.InMemoryMediaSize);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("codec")]
    [InlineData("duration")]
    [InlineData("channels")]
    [InlineData("rate")]
    [InlineData("loop")]
    [InlineData("failed")]
    public async Task InvalidSecondOutputNeverPublishesFirst(string fault)
    {
        tools.Fault = fault;
        if (fault == "failed")
            await Assert.ThrowsAsync<IOException>(() => ConvertSet());
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Empty(root.GetDirectories());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    [InlineData(-48000, false)]
    public async Task RefusesInvalidPcm(int delta, bool partial)
    {
        tools.FrameDelta = delta;
        tools.Partial = partial;
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Empty(tools.Combined);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task CancellationDuringEncodingRemovesStagedFiles()
    {
        using var cancel = new CancellationTokenSource();
        tools.Cancel = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConvertSet(token: cancel.Token));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task RejectsUnsafeOutputAndMissingExecutables()
    {
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = request.ReplacementPath }));
        string parent = root.CreateSubdirectory("Extracted").FullName;
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = Path.Combine(parent, "set") }));
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        await Assert.ThrowsAsync<IOException>(() => ConvertSet(request with { OutputDirectory = Path.Combine(root.FullName, "Paks") }));
        Assert.Null(tools.Decoded);
        await Assert.ThrowsAsync<FileNotFoundException>(() => ReplacementConverter.ConvertAsync(
            request with { FfmpegPath = Path.Combine(root.FullName, "missing.exe") }));
        Assert.Single(root.GetDirectories());
    }

    [Fact]
    public async Task ConflictingOriginalFormatsPreventConversion()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4806, 48000), Data()));
        File.WriteAllBytes(Path.Combine(root.FullName, "58.wem"), Riff(Format(22050, 44100), Data()));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Contains("different audio formats", error.Message);
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task OriginalWithSampleLoopIsNotSilentlyReplaced()
    {
        File.WriteAllBytes(request.BankPath, Pair());
        File.WriteAllBytes(Path.Combine(root.FullName, "57.wem"), Riff(Format(4806, 48000), Sampler(0, 48), Data()));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Contains("sample loop", error.Message);
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task UnsupportedRouteRejectedBeforeDecode()
    {
        File.WriteAllBytes(request.BankPath, Pair(streamType: 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => ConvertSet());
        Assert.Null(tools.Decoded);
        Assert.Empty(root.GetDirectories());
    }
}

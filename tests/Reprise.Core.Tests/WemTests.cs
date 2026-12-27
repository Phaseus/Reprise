using static Reprise.Core.Tests.Fixture;
using static Reprise.Core.Tests.WemFixture;

namespace Reprise.Core.Tests;

public sealed class WemTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-Wem-");
    public void Dispose() => directory.Delete(recursive: true);

    private WemReport Inspect(byte[] bytes, string name = "0057.WEM")
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, bytes);
        var timestamp = File.GetLastWriteTimeUtc(path);
        using var readLock = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var report = WemInspector.InspectFile(path);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        return report;
    }

    [Fact]
    public void ReadsPerChannelFramesAtFullPrecisionAndAnInclusiveForwardLoop()
    {
        byte[] bytes = Riff(Format(44101, 44100, 4), Chunk("junk", [0, 1]), Sampler(20, 44100), Data());
        var report = Inspect(bytes);
        Assert.False(report.HasErrors);
        Assert.Equal(57u, report.MediaId);
        Assert.Equal(bytes.Length, report.Size);
        var metadata = Assert.IsType<WemMetadata>(report.Metadata);
        Assert.Equal("Wwise Vorbis", metadata.Codec);
        Assert.Equal(4, metadata.Channels);
        Assert.Equal(44100u, metadata.SampleRateHz);
        Assert.Equal(44101, metadata.SampleCount);
        Assert.Equal(44101000.0 / 44100, metadata.DurationMs);
        Assert.Equal(5u, metadata.DataSize);
        Assert.Equal(bytes.Length - 5, metadata.DataOffset);
        Assert.Equal(new WemLoop(20, 44101), metadata.Loop);
    }

    [Fact]
    public void AcceptsOnlyOneZeroPadAfterOddFinalData()
    {
        var report = Inspect(Riff(Format(), Data(), [0]));
        Assert.Equal(5u, report.Metadata!.DataSize);
        Assert.Equal(report.Size - 1, report.Metadata.DataOffset + 5);
        Assert.True(Inspect(Riff(Format(), Data(), [1])).HasErrors);
        Assert.True(Inspect(Riff(Format(), Data(), [0, 0])).HasErrors);
        Assert.True(Inspect(Riff(Format(), Chunk("data", new byte[6]), [0])).HasErrors);
    }

    [Fact]
    public void ReadsPcmFramesAndDoesNotGuessIdsOrSampleCounts()
    {
        var report = Inspect(Pcm(), "intro.wem");
        Assert.Null(report.MediaId);
        Assert.Equal(2, report.Metadata!.SampleCount);
        Assert.Equal("PCM16", report.Metadata.Codec);
        Assert.Null(report.Metadata.Loop);
        Assert.True(Inspect(Pcm(alignment: 0)).HasErrors);
        Assert.True(Inspect(Pcm(length: 7)).HasErrors);
        Assert.Null(Inspect(Pcm(), "4294967296.wem").MediaId);
    }

    [Fact]
    public void RejectsMalformedAndUnsupportedFormats()
    {
        byte[][] formats =
        [
            Format(rate: 0), Format(channels: 0), Format(channels: 256), Format(samples: 0), Format(samples: -1),
            Format(seekSize: 2), Format(audioStart: 5), Format(audioStart: uint.MaxValue),
            Format(tag: 0x3041), Format(extension: 46), Format(large: 14), Format(small: 12),
            Chunk("fmt ", new byte[15]), Chunk("fmt ", new byte[18])
        ];
        foreach (var format in formats)
        {
            var report = Inspect(Riff(format, Data()));
            Assert.True(report.HasErrors);
            Assert.Null(report.Metadata);
            Assert.Equal("fmt ", report.Diagnostic!.Chunk);
            Assert.Equal(12, report.Diagnostic.Offset);
        }
    }

    [Fact]
    public void RejectsRiffBoundaryFailuresMissingAndDuplicateChunks()
    {
        byte[][] banks =
        [
            [], "RIFX\u0004\0\0\0WAVE"u8.ToArray(), Chunk("RIFF", "xxxx"u8.ToArray()),
            Riff(Format()), Riff(Data()), Riff(Format(), Chunk("data", [])),
            Riff(Format(), Format(), Data()), Riff(Format(), Data(), Data()),
            Riff(Format(), Chunk("data", [], uint.MaxValue)), Riff(Format(), Data(), [1, 2]),
            Riff(Format(), Data(), Chunk("vorb", [1, 2])), [.. Riff(Format(), Data()), 0]
        ];
        foreach (var bytes in banks)
            Assert.True(Inspect(bytes).HasErrors);
    }

    [Theory]
    [InlineData(7u, 6u, 1u)]
    [InlineData(0u, 4801u, 1u)]
    [InlineData(0u, uint.MaxValue, 1u)]
    [InlineData(0u, 50u, uint.MaxValue)]
    public void RejectsInvalidLoopBoundsAndCounts(uint start, uint end, uint count)
    {
        var report = Inspect(Riff(Format(), Sampler(start, end, count), Data()));
        Assert.True(report.HasErrors);
        Assert.Equal("smpl", report.Diagnostic!.Chunk);
    }

    [Fact]
    public void EveryTruncatedPrefixIsRejected()
    {
        var bank = Riff(Format(), Data());
        for (int i = 0; i < bank.Length; i++)
            Assert.True(Inspect(bank[..i]).HasErrors);
    }

    [Fact]
    public async Task DirectoryScanContinuesPastErrorsAndHonorsCancellation()
    {
        var empty = await WemInspector.InspectAsync(directory.FullName).SingleAsync();
        Assert.True(empty.HasErrors);
        Inspect(Riff(Format(), Data()));
        Inspect([], "bad.wem");
        Inspect([], "other.bnk");
        var nested = directory.CreateSubdirectory("Voice");
        File.WriteAllBytes(Path.Combine(nested.FullName, "sample.Wem"), Pcm());
        var reports = await WemInspector.InspectAsync(directory.FullName).ToListAsync();
        Assert.Equal(3, reports.Count);
        Assert.Single(reports, r => r.HasErrors);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await WemInspector.InspectAsync(directory.FullName, new CancellationToken(true)).ToListAsync());
    }
}

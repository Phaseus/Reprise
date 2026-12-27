using System.Buffers.Binary;
using System.Security.Cryptography;
using static Reprise.Core.Tests.Fixture;
using static Reprise.Core.Tests.MusicFixture;

namespace Reprise.Core.Tests;

public sealed class ReplacementTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-Replacements-");
    public void Dispose() => directory.Delete(recursive: true);

    private string Write(string name, byte[] data)
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private ReplacementReport Read(string extension, byte[] bytes)
    {
        string path = Write("input." + extension, bytes);
        var timestamp = File.GetLastWriteTimeUtc(path);
        using var readLock = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = ReplacementAudioInspector.InspectFile(path);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        return result;
    }

    private static byte[] Wave(int frames, bool floating = false, int? fact = null, bool extended = false)
    {
        int width = floating ? 4 : 2;
        ushort type = (ushort)(floating ? 3 : 1);
        var fmt = Chunk("fmt ", Bytes(w =>
        {
            w.Write(extended ? (ushort)0xFFFE : type);
            w.Write((ushort)1);
            w.Write(4000);
            w.Write(4000 * width);
            w.Write((ushort)width);
            w.Write((ushort)(width * 8));
            if (extended)
            {
                w.Write((ushort)22);
                w.Write((ushort)(width * 8));
                w.Write(0u);
                w.Write(new Guid(type, 0, 16, 128, 0, 0, 170, 0, 56, 155, 113).ToByteArray());
            }
        }));
        byte[] odd = [.. Chunk("junk", [0]), 0];
        byte[] extra = fact.HasValue ? Chunk("fact", Bytes(w => w.Write(fact.Value))) : [];
        return WemFixture.Riff(odd, fmt, extra, Chunk("data", new byte[frames * width]));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void WaveSupportsPaddingFloatAndExtensible(bool floating, bool extended)
    {
        var input = Read("WaV", Wave(4801, floating, 4801, extended));
        Assert.Equal(1200.25, input.Metadata!.DurationMs);
        Assert.Equal(floating ? 32 : 16, input.Metadata.BitsPerSample);
        Assert.Equal(1, input.Metadata.Channels);
    }

    [Fact]
    public void RejectsInconsistentWaveSizesAndFrames()
    {
        Assert.True(Read("wav", Wave(1, true, 2)).HasErrors);
        Assert.True(Read("wav", Wave(1)[..^1]).HasErrors);
        Assert.True(Read("wav", WemFixture.Pcm(alignment: 0)).HasErrors);
        Assert.True(Read("wav", WemFixture.Pcm(length: 7)).HasErrors);
        Assert.True(Read("wav", WemFixture.Riff(Chunk("fmt ", [], uint.MaxValue))).HasErrors);
        Assert.True(Read("wav", WemFixture.Riff(WemFixture.Format(), WemFixture.Data())).HasErrors);
    }

    private static byte[] Frame(bool highRate = false)
    {
        byte[] frame = new byte[highRate ? 626 : 417];
        frame[0] = 0xFF;
        frame[1] = 0xFB;
        frame[2] = highRate ? (byte)0xB0 : (byte)0x90;
        return frame;
    }

    [Fact]
    public void Mp3CountsVariableBitrateFramesBetweenTags()
    {
        var report = Read("mp3", [.. "ID3"u8, 3, 0, 0, 0, 0, 0, 2, 0, 0,
            .. Frame(), .. Frame(true), .. "TAG"u8, .. new byte[125]]);
        Assert.Equal(2304, report.Metadata!.SampleCount);
        Assert.Equal(44100, report.Metadata.SampleRateHz);
        Assert.Contains("unknown", report.Metadata.TimingBasis);
    }

    [Fact]
    public void XingExcludesMetadataFrameAndAppliesDelayAndPadding()
    {
        var tag = Frame();
        "Xing"u8.CopyTo(tag.AsSpan(36));
        tag[43] = 1;
        tag[47] = 2;
        "LAME"u8.CopyTo(tag.AsSpan(48));
        tag[69] = 0x24; // delay 576
        tag[70] = 0x01;
        tag[71] = 0x00; // padding 256
        var report = Read("mp3", [.. tag, .. Frame(), .. Frame()]);
        Assert.Equal(2304 - 576 - 256, report.Metadata!.SampleCount);
        Assert.True(Read("mp3", [.. tag, .. Frame()]).HasErrors);
    }

    [Fact]
    public void Mp3RejectsBadTagHeaderAndTruncatedFrames()
    {
        Assert.True(Read("mp3", [.. "ID3"u8, 4, 0, 0, 255, 0, 0, 0]).HasErrors);
        Assert.True(Read("mp3", [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 80]).HasErrors);
        Assert.True(Read("mp3", [0xFF, 0xFF, 0xFF, 0xFF]).HasErrors);
        Assert.True(Read("mp3", Frame()[..^1]).HasErrors);
        var changed = Frame();
        changed[2] |= 4;
        Assert.True(Read("mp3", [.. Frame(), .. changed]).HasErrors);
    }

    private static byte[] Page(uint sequence, byte flags, long granule, params byte[][] packets)
    {
        var bytes = Bytes(w =>
        {
            w.Write("OggS"u8);
            w.Write((byte)0);
            w.Write(flags);
            w.Write(granule);
            w.Write(17u);
            w.Write(sequence);
            w.Write(0u);
            w.Write(checked((byte)packets.Sum(packet => packet.Length / 255 + 1)));
            foreach (var packet in packets)
            {
                for (int i = 255; i <= packet.Length; i += 255)
                    w.Write((byte)255);
                w.Write((byte)(packet.Length % 255));
            }
            foreach (var packet in packets)
                w.Write(packet);
        });
        uint crc = 0;
        foreach (byte b in bytes)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++)
                crc = (crc << 1) ^ ((crc & 0x80000000) == 0 ? 0 : 0x04c11db7u);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), crc);
        return bytes;
    }

    private static byte[] Ogg(uint lastPage = 2, long end = 48001)
    {
        byte[] identification = [1, .. "vorbis"u8, 0, 0, 0, 0, 2, 128, 187, 0, 0, .. new byte[12], 0xB8, 1];
        return [.. Page(0, 2, 0, identification),
            .. Page(1, 0, 0, [3, .. "vorbis"u8], [5, .. "vorbis"u8]),
            .. Page(lastPage, 4, end, Enumerable.Repeat(new byte[] { 0, 0 }, 48).ToArray())];
    }

    // Only the third Vorbis header is real (FFmpeg libvorbis quality 9, no recorded audio).
    // One short block, then 18 long blocks yield 576 + 17 * 1024 frames before trimming.
    private static byte[] EncoderInput(byte channels, int rate, long end = 17981, bool corruptSetup = false)
    {
        using var header = typeof(ReplacementTests).Assembly.GetManifestResourceStream(
            $"Reprise.Core.Tests.Fixtures.libvorbis-q9-{channels}.setup")!;
        byte[] setup = new byte[header.Length];
        header.ReadExactly(setup);
        if (corruptSetup) setup[^1] ^= 1;
        byte[] identification = [1, .. "vorbis"u8, 0, 0, 0, 0, channels, .. new byte[16], 0xB8, 1];
        BinaryPrimitives.WriteInt32LittleEndian(identification.AsSpan(12), rate);
        byte[][] packets = [[0xA4, 0xCA], [0x7E, 0xFA, 0x30], .. Enumerable.Repeat(new byte[] { 0x1E }, 17)];
        return [.. Page(0, 2, 0, identification), .. Page(1, 0, 0, [3, .. "vorbis"u8], setup),
            .. Page(2, 4, end, packets)];
    }

    [Theory]
    [InlineData(1, 44100, "6F90865CD99CBADB9A7013E769C3D4AB91EBB555ED190D2B6C27F282790821B7")]
    [InlineData(2, 48000, "79B1BEA59FF76F37876FC85EC42611A21F8E2B489059DBACF3FE8B44BFBA51F2")]
    public void NativeWemMatchesReference(byte channels, int rate, string digest)
    {
        byte[] bytes = EncoderInput(channels, rate);
        string input = Write("input.ogg", bytes);
        string target = Path.Combine(directory.FullName, "output.wem");
        NativeVorbisWriter.Write(input, target, default);
        var audio = WemInspector.InspectFile(target).Metadata!;
        Assert.Equal(17981, audio.SampleCount);
        Assert.Equal(channels, audio.Channels);
        Assert.Equal((uint)rate, audio.SampleRateHz);
        // Independent wem.py output with the v145 channel configuration and allocation fields.
        Assert.Throws<IOException>(() => NativeVorbisWriter.Write(input, target, default));
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))));
        Assert.Equal(bytes, File.ReadAllBytes(input));
    }

    [Fact]
    public void NativeWemRejectsUnverifiedProfilesAndInvalidTimingBeforeWriting()
    {
        string target = Path.Combine(directory.FullName, "output.wem");
        foreach (byte[] bytes in new[] { Ogg(), EncoderInput(2, 32000), EncoderInput(2, 48000, corruptSetup: true),
            EncoderInput(1, 44100, 17985), EncoderInput(1, 44100, 16000) })
        {
            string input = Write("input.ogg", bytes);
            Assert.Throws<InvalidDataException>(() => NativeVorbisWriter.Write(input, target, default));
            Assert.False(File.Exists(target));
        }
        string valid = Write("input.ogg", EncoderInput(2, 48000));
        Assert.Throws<OperationCanceledException>(() => NativeVorbisWriter.Write(valid, target, new(true)));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void OggUsesFinalGranuleAndRejectsCorruptionOrChaining()
    {
        var bytes = Ogg();
        var metadata = Read("ogg", bytes).Metadata!;
        Assert.Equal(48001, metadata.SampleCount);
        Assert.Equal(48000, metadata.SampleRateHz);
        Assert.True(Read("ogg", Ogg(4)).HasErrors);
        Assert.True(Read("ogg", Ogg(end: -1)).HasErrors);
        Assert.True(Read("ogg", Ogg(end: long.MaxValue)).HasErrors);
        Assert.True(Read("ogg", [.. bytes, .. bytes]).HasErrors);
        bytes[^1] ^= 1;
        Assert.True(Read("ogg", bytes).HasErrors);
    }

    [Fact]
    public void EveryIncompleteOggPrefixFails()
    {
        var bytes = Ogg();
        for (int i = 0; i < bytes.Length; i++)
            Assert.True(Read("ogg", bytes[..i]).HasErrors);
    }

    [Theory]
    [InlineData(4801, 0, 0)]
    [InlineData(5001, 50, 0)]
    [InlineData(4601, 0, 50)]
    public async Task PreviewPreservesSignedTrimsAndCueMargins(int frames, double cutoff, double silence)
    {
        string path = Write("single.bnk", [.. Header(), .. Objects(Event(20), Action(50), Segment(), FullTrack())]);
        var result = await ReplacementSimulator.SimulateAsync(path, 57, Write("music.wav", Wave(frames))).SingleAsync();
        var part = result.Main!;
        Assert.Equal(cutoff, part.PotentialCutoffMs);
        Assert.Equal(silence, part.PotentialSilenceMs);
        Assert.Equal(1188.125 + cutoff - silence, part.Proposed!.ClipEndMs);
        Assert.Equal(50.125, part.Proposed.EntryMs);
        Assert.Equal(1100 + cutoff - silence, part.Proposed.ExitMs);
        Assert.Equal(88.125, part.Proposed.SegmentDurationMs - part.Proposed.ExitMs);
        Assert.Equal(MediaStatus.Missing, part.OriginalMediaStatus);
    }

    [Fact]
    public async Task TooShortReplacementAndConflictingOriginalWithholdProposal()
    {
        string bank = Write("single.bnk", [.. Header(), .. Objects(Event(20), Action(50), Segment(), FullTrack())]);
        var tiny = await ReplacementSimulator.SimulateAsync(bank, 57, Write("tiny.wav", Wave(1))).SingleAsync();
        Assert.Null(tiny.Main!.Proposed);
        Assert.Equal(1188.125, tiny.Main.PotentialSilenceMs);
        Write("57.wem", WemFixture.Pcm());
        var bad = await ReplacementSimulator.SimulateAsync(bank, 57, Write("music.wav", Wave(4000))).SingleAsync();
        Assert.Equal(MediaStatus.Mismatch, bad.Main!.OriginalMediaStatus);
        Assert.Null(bad.Main.Proposed);
    }

    [Fact]
    public async Task SequenceSplitsOnceAtNearestFrameThenRepeatsParentWithoutTouchingInputs()
    {
        var bank = Pair();
        var audio = Wave(4000);
        string path = Write("pair.bnk", bank);
        string input = Write("full.wav", audio);
        using var bankLock = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var audioLock = File.Open(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = await ReplacementSimulator.SimulateAsync(path, 58, input, 57).SingleAsync();
        Assert.False(result.HasErrors, result.Error);
        var sequence = result.Sequence!;
        Assert.Equal(401, sequence.SplitSample);
        Assert.Equal(new LoopSetting(400, 1, 0), sequence.Group);
        Assert.Equal(new LoopSetting(401, 1, 1), sequence.Intro);
        Assert.Equal(new LoopSetting(402, 0, 1), sequence.Theme);
        Assert.Equal(result.Intro!.EndSampleExclusive, result.Main!.StartSample);
        Assert.Equal(4000, result.Main.EndSampleExclusive);
        Assert.Equal(1000, result.Intro.ReplacementDurationMs + result.Main.ReplacementDurationMs);
        Assert.Equal(899.75, result.Main.Proposed!.ExitMs);
        Assert.Equal(bank, File.ReadAllBytes(path));
        Assert.Equal(audio, File.ReadAllBytes(input));
        Assert.Equal(2, directory.GetFiles().Length);
    }

    [Fact]
    public async Task AConflictingIntroWithholdsBothTimingProposals()
    {
        string path = Write("pair.bnk", Pair());
        Write("57.wem", WemFixture.Pcm());
        var preview = await ReplacementSimulator.SimulateAsync(path, 58, Write("full.wav", Wave(4000)), 57).SingleAsync();
        Assert.Null(preview.Sequence);
        Assert.Null(preview.Intro!.Proposed);
        Assert.Null(preview.Main!.Proposed);
        Assert.NotNull(preview.Main.ProposalBlocked);
    }

    [Fact]
    public async Task RejectsUnverifiedPairsAmbiguousRoutesAndShortFiles()
    {
        string audio = Write("music.wav", Wave(4000));
        string bank = Write("pair.bnk", Pair());
        Assert.True((await ReplacementSimulator.SimulateAsync(bank, 57, audio, 58).SingleAsync()).HasErrors);
        Assert.True((await ReplacementSimulator.SimulateAsync(bank, 58, audio, 99).SingleAsync()).HasErrors);
        Assert.True((await ReplacementSimulator.SimulateAsync(bank, 99, audio).SingleAsync()).HasErrors);
        Assert.True((await ReplacementSimulator.SimulateAsync(bank, 58, Write("tiny.wav", Wave(50)), 57).SingleAsync()).HasErrors);
        foreach (var invalid in new[] { Pair(themeLoop: 1), Pair(seamless: false) })
            Assert.True((await ReplacementSimulator.SimulateAsync(Write("pair.bnk", invalid), 58, audio, 57).SingleAsync()).HasErrors);
        string shared = Write("shared.bnk", [.. Header(), .. Objects(Event(20, 20), Action(50), Segment(), FullTrack())]);
        Assert.True((await ReplacementSimulator.SimulateAsync(shared, 57, audio).SingleAsync()).HasErrors);
    }

    [Fact]
    public async Task FolderSimulatesEverySupportedFileAndCancellationPropagates()
    {
        Write("pair.bnk", Pair());
        Write("one.ogg", Ogg());
        Write("two.mp3", Frame());
        Write("three.wav", []);
        var results = await ReplacementSimulator.SimulateAsync(directory.FullName, 58, directory.FullName).ToListAsync();
        Assert.Equal(3, results.Count);
        Assert.Single(results, r => r.HasErrors);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ReplacementSimulator.SimulateAsync(directory.FullName, 58, directory.FullName,
                cancellationToken: new(true)).ToListAsync());
    }
}

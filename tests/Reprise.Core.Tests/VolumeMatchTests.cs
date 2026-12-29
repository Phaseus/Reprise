using System.Runtime.InteropServices;
using System.Text.Json;

namespace Reprise.Core.Tests;

public sealed class VolumeMatchTests
{
    [Theory]
    [InlineData(-20, -12, -2, -8, false)]
    [InlineData(-16, -22, -9, 6, false)]
    [InlineData(-16, -22, -3, 2, true)]
    [InlineData(-16, -60, -49, 24, true)]
    [InlineData(-16, -16, 1, -2, true)]
    public void MatchUsesTheOriginalAndLimitsPeakOrExcessiveBoost(int original, int replacement, int peak,
        int expected, bool limited)
    {
        var match = new VolumeMatch(original, replacement, peak);
        Assert.Equal(expected, match.GainDb);
        Assert.Equal(limited, match.Limited);
        Assert.Equal(Math.Pow(10, expected / 20d), match.LinearGain, 8);
    }

    [Fact]
    public void ReadOnlyInputMeasurementsAndRejectInvalidOrSilentReports()
    {
        var stats = VolumeMatch.ReadMeasurement("""
            Input #0
            { "input_i": "-17.53", "input_tp": "-1.03", "output_i": "-24.00" }
            Done
            """, "replacement");
        Assert.Equal((-17.53m, -1.03m), stats);
        foreach (var report in new[] { "", "{", "{bad}", "{}", """{"input_i":"NaN"}""",
            """{"input_i":"-inf","input_tp":"-inf"}""", """{"input_i":"-30","input_tp":false}""" })
            Assert.Throws<InvalidDataException>(() => VolumeMatch.ReadMeasurement(report, "original"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<VolumeMatch>("{}"));
        var edit = new SongEdit(1, null, "song.wav", 0, [], false, default) { VolumeMatch = new(-16, -200, 8) };
        Assert.Throws<InvalidDataException>(() => ModProject.ValidateSet([edit]));
        Assert.Throws<InvalidDataException>(() => new PreviewCursor(new([], 48000, 1, [], null)).SetVolumeMatch(edit.VolumeMatch));
    }

    [Fact]
    public void GainAppliesToAuditionAndPlaybackWithoutMutatingOrWrappingPcm()
    {
        short[] source = [1000, -1000, 30000, -30000];
        var pcm = MemoryMarshal.AsBytes(source.AsSpan()).ToArray();
        var cursor = new PreviewCursor(new(pcm, 48000, 2, [], null));
        cursor.SetRegion(new("Loop", 0, 2, RepeatMode.Continuous));
        cursor.SetVolumeMatch(new(-16, -22, -10));
        var result = new byte[pcm.Length];
        cursor.SetAudition(true);
        cursor.Read(result);
        Assert.Equal<short>([1995, -1995, short.MaxValue, short.MinValue],
            MemoryMarshal.Cast<byte, short>(result.AsSpan()).ToArray());
        cursor.SetAudition(false);
        var normal = new byte[pcm.Length];
        cursor.Read(normal);
        Assert.Equal(result, normal);
        cursor.SetVolumeMatch(null);
        cursor.Read(normal);
        Assert.Equal(pcm, normal);
        Assert.Equal(source, MemoryMarshal.Cast<byte, short>(pcm.AsSpan()).ToArray());
    }

    [Fact]
    public void SeekingIntoTheUnexportedTailKeepsGainButDoesNotExtendTheFade()
    {
        short[] source = [1000, 1000, 1000, 1000, 1000];
        var pcm = MemoryMarshal.AsBytes(source.AsSpan()).ToArray();
        var cursor = new PreviewCursor(new(pcm, 8000, 1, [], null));
        cursor.SetRegion(new("Loop", 0, 2, RepeatMode.Continuous));
        cursor.SetFades(new(0, .25m));
        cursor.SetVolumeMatch(new(-22, -16, -1));
        cursor.Seek(3);
        byte[] output = new byte[4];
        Assert.Equal(4, cursor.Read(output));
        Assert.Equal<short>([501, 501], MemoryMarshal.Cast<byte, short>(output.AsSpan()).ToArray());
    }

    [Fact]
    public async Task CancellationMissingToolAndShortSourcesFailBeforeProcessing()
    {
        var audio = new PreviewAudio([0, 0], 8000, 1, [], null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VolumeMatch.MeasureAsync(audio, audio, "", new(true)));
        await Assert.ThrowsAsync<IOException>(() => VolumeMatch.MeasureAsync(audio, audio, "", default));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            VolumeMatch.MeasureAsync(audio, audio, typeof(VolumeMatch).Assembly.Location, default));
        Assert.Contains("400 ms", error.Message);
    }
}

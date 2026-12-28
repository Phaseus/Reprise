using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class EncoderSettingsTests
{
    [Fact]
    public void AutomaticPrefersDetectedAuthoringEvenWithAnExistingWav2WemPath()
    {
        if (!OperatingSystem.IsWindows()) return;

        var console = DependencySetup.Discover().Console;
        // Only file existence matters for the fallback. Never run either encoder.
        var settings = new GameSettings("Example", "assets", "", "", "ffmpeg", "vgmstream-cli",
            console ?? "", typeof(EncoderSettingsTests).Assembly.Location);
        var expected = SetupDiscovery.IsAuthoringInstall(console) ? WemEncoder.WwiseConsole : WemEncoder.Wav2Wem;
        Assert.Equal(expected, settings.SelectedEncoder);
        Assert.Equal(WemEncoder.Wav2Wem, (settings with { Encoder = WemEncoder.Wav2Wem }).SelectedEncoder);
    }

    [Theory]
    [InlineData(WemEncoder.Wav2Wem, "wav2wem.exe")]
    [InlineData(WemEncoder.WwiseConsole, "WwiseConsole.exe")]
    public void OnlyWindowsUsesSavedWindowsEncoder(WemEncoder encoder, string path)
    {
        var settings = new GameSettings("Example", "assets", "", "", "ffmpeg", "vgmstream-cli",
            "WwiseConsole.exe", "wav2wem.exe", encoder);
        Assert.Equal(OperatingSystem.IsLinux() ? WemEncoder.NativeVorbis : encoder, settings.SelectedEncoder);
        Assert.Equal(OperatingSystem.IsLinux() ? "ffmpeg" : path, settings.PathFor(settings.SelectedEncoder));
    }
}

using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class EncoderSettingsTests
{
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

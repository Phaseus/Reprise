using System.Text.Json;
using Reprise.Core;

namespace Reprise.Desktop;

public sealed record GameSettings(string Name, string Assets, string Profile, string Output,
    string Ffmpeg, string Vgmstream, string Console, string Wav2Wem = "", WemEncoder? Encoder = null)
{
    internal WemEncoder SelectedEncoder => OperatingSystem.IsLinux() ? WemEncoder.NativeVorbis :
        Encoder is WemEncoder.Wav2Wem or WemEncoder.WwiseConsole ? Encoder.Value :
        SetupDiscovery.DefaultEncoder(Wav2Wem, Console);
    internal string PathFor(WemEncoder encoder) => encoder switch
    {
        WemEncoder.NativeVorbis => Ffmpeg,
        WemEncoder.WwiseConsole => Console,
        _ => Wav2Wem
    };
    public GameProfile? ReadProfile() => Profile.Length == 0 ? null : GameProfile.Load(Profile, Name);
}

public sealed record Preferences(string? LastGame, GameSettings[] Games)
{
    // Portable local preferences are separate from the shareable, data-only game profile.
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Reprise.local.json");

    // An empty preferences file records a first launch even if no game was added.
    public static Preferences? Read(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path))
            return null;
        using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024)
            throw new InvalidDataException("Reprise.local.json exceeds 1 MiB.");
        var config = JsonSerializer.Deserialize<Preferences>(file);
        if (config?.Games == null || config.Games.Any(g => g == null || string.IsNullOrWhiteSpace(g.Name) ||
            string.IsNullOrWhiteSpace(g.Assets) || g.Profile == null || g.Output == null ||
            g.Ffmpeg == null || g.Vgmstream == null || g.Console == null || g.Wav2Wem == null ||
            g.Encoder is { } encoder && !Enum.IsDefined(encoder)))
            throw new InvalidDataException("Invalid Reprise.local.json. Check the saved game paths.");
        if (config.Games.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != config.Games.Length)
            throw new InvalidDataException("Duplicate game names in Reprise.local.json.");
        return config;
    }

    public void Save(string? path = null, bool overwrite = true)
    {
        path ??= FilePath;
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, this, new JsonSerializerOptions { WriteIndented = true });
            File.Move(temp, path, overwrite);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}

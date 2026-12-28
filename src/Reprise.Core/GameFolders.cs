namespace Reprise.Core;

public static class GameFolders
{
    // Rider and dotnet builds run under the solution tree. Portable copies own their folders.
    public static string ApplicationRoot(string executableDirectory)
    {
        var directory = new DirectoryInfo(executableDirectory);
        for (var parent = directory; parent != null; parent = parent.Parent)
            if (File.Exists(Path.Combine(parent.FullName, "Reprise.slnx")))
                return parent.FullName;
        return directory.FullName;
    }

    public static string Config(string applicationDirectory, string gameName) =>
        Path.Combine(applicationDirectory, "Config", FolderName(gameName));

    internal static string OutputName(string value)
    {
        string name = value.Trim();
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.Length is 0 or > 100 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            device is "CON" or "PRN" or "AUX" or "NUL" ||
            device.Length == 4 && (device[..3] is "COM" or "LPT") && "123456789¹²³".Contains(device[3]))
            throw new InvalidDataException("Choose a valid Windows name of 1–100 characters without a path.");
        return name;
    }

    public static string Projects(string gameOutput) => Path.Combine(gameOutput, "Projects");

    public static void CreateOutputDirectory(string path)
    {
        CheckOutsidePaks(path);
        SoundBankWriter.CheckOutputDirectory(new DirectoryInfo(path));
        Directory.CreateDirectory(path);
    }

    private static string FolderName(string gameName)
    {
        string name = gameName.Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new InvalidDataException("Choose a game name that can be used as a folder name.");

        return name;
    }

    public static string Output(string applicationDirectory, string outputRoot, string gameName)
    {
        string name = FolderName(gameName);
        string root = string.IsNullOrWhiteSpace(outputRoot)
            ? Path.Combine(applicationDirectory, "Output") : outputRoot;
        string path = Path.Combine(Path.GetFullPath(root), name);
        CheckOutsidePaks(path);
        return path;
    }

    private static void CheckOutsidePaks(string path)
    {
        for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
            if (parent.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose an output folder outside the game's Paks directory.");
    }
}

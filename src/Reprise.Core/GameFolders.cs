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
        for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
            if (parent.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose an output folder outside the game's Paks directory.");
        return path;
    }
}

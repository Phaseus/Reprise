using Reprise.Core;

namespace Reprise.Desktop;

internal static class AppFolders
{
    internal static readonly string Root = GameFolders.ApplicationRoot(AppContext.BaseDirectory);
    internal static string Config => Path.Combine(Root, "Config");
    internal static string Output => Path.Combine(Root, "Output");
    private static string Assets => Path.GetFullPath(Path.Combine(Root, "..", "Reprise-Assets"));

    internal static string ReplacementAudio =>
        FirstFolder(Path.Combine(Assets, "ReplacementAudio"), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));

    internal static string Extracted(string game)
    {
        string id = game.Replace(" ", "");
        if (id.Length > 0 && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !id.EndsWith('.'))
            return FirstFolder(Path.Combine(Assets, id, "Extracted"), Assets);
        return FirstFolder(Assets);
    }

    internal static string FirstFolder(params string?[] choices) =>
        choices.FirstOrDefault(Directory.Exists) ?? Root;
}

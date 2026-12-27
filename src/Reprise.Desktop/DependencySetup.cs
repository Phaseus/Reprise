using System.Diagnostics;
using Reprise.Core;

namespace Reprise.Desktop;

internal static class DependencySetup
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Microsoft = Path.Combine(Local, "Microsoft");
    private static readonly string Winget = Path.Combine(Microsoft, "WindowsApps", "winget.exe");

    internal static ToolPaths Discover()
    {
        if (OperatingSystem.IsLinux())
            return FindLinuxTools(AppFolders.Root, Environment.GetEnvironmentVariable("PATH") ?? "");

        string[] programs = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(Local, "Programs")];
        var paths = new List<string> { Path.Combine(Microsoft, "WinGet", "Links") };
        var portable = new[] { Path.Combine(AppFolders.Root, "Tools"), Path.Combine(AppContext.BaseDirectory, "Tools") };
        paths.AddRange(portable);
        foreach (var folder in programs.Concat(portable))
        {
            paths.Add(Path.Combine(folder, "FFmpeg", "bin"));
            paths.Add(Path.Combine(folder, "vgmstream"));
            paths.Add(Path.Combine(folder, "wav2wem"));
        }
        string? wwise = Environment.GetEnvironmentVariable("WWISEROOT");
        if (!string.IsNullOrEmpty(wwise))
            paths.Add(Path.Combine(wwise, "Authoring", "x64", "Release", "bin"));
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            paths.AddRange((Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';')
                .Select(s => Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'))));
        return SetupDiscovery.FindTools(paths, programs.Select(dir => Path.Combine(dir, "Audiokinetic")));
    }

    internal static ToolPaths FindLinuxTools(string root, string searchPath)
    {
        var directories = searchPath.Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified).Prepend(Path.Combine(root, "Tools")).Distinct().ToArray();
        string? Find(LinuxDecoderInstaller decoder)
        {
            var portable = Path.Combine(root, decoder.RelativePath);
            if (IsDecoderExecutable(portable)) return portable;
            return directories.Select(dir => Path.Combine(dir, Path.GetFileName(portable))).FirstOrDefault(IsDecoderExecutable);
        }
        return new(Find(LinuxDecoderInstaller.Ffmpeg), Find(LinuxDecoderInstaller.Vgmstream), null);
    }

    internal static bool IsDecoderExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return Path.IsPathFullyQualified(path) && (File.GetUnixFileMode(path) & execute) != 0;
    }

    internal static async Task InstallAsync(bool ffmpeg)
    {
        if (!File.Exists(Winget))
            throw new IOException("Install Windows App Installer to use WinGet, or browse to an existing executable.");
        string package = ffmpeg ? "Gyan.FFmpeg" : "vgmstream.vgmstream";
        var start = new ProcessStartInfo(Winget)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "install", "--id", package, "--exact", "--source", "winget", "--scope", "user",
                "--no-upgrade", "--disable-interactivity" }
        };
        using var process = Process.Start(start) ?? throw new IOException("Could not start WinGet.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string message = ((await output) + " " + (await error)).Trim();
        if (process.ExitCode != 0)
            throw new IOException($"WinGet could not install {package}. {message[Math.Max(0, message.Length - 220)..]}");
    }
}

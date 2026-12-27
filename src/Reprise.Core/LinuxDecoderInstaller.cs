using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Reprise.Core;

/// <summary>Installs a pinned Linux x64 decoder beside Reprise, without running the downloaded program.</summary>
public sealed class LinuxDecoderInstaller
{
    private const string FfmpegRelease = "ffmpeg-n9.1-7-gb19b76de55-linux64-lgpl-9.1";

    // Pin both the upstream archive and the one executable we extract from it.
    public static LinuxDecoderInstaller Ffmpeg { get; } = new(
        "FFmpeg", "9.1 (2026-11-30)", "FFmpeg-Builds/FFmpeg-Builds",
        $"autobuild-2026-11-30-12-45/{FfmpegRelease}.tar.xz", $"{FfmpegRelease}/bin/ffmpeg", "Tools/FFmpeg/bin/ffmpeg",
        58_722_972, "BF268EC74D429D326B1AABCCE78012D463F383ADA0A2D1C438F9343A753CB1D6",
        145_953_296, "1D77103DB4F2876F9016F76E2ED1A36E75655EEFDA8E8BCDF003898116B2E341");

    public static LinuxDecoderInstaller Vgmstream { get; } = new(
        "vgmstream", "r2168", "vgmstream/vgmstream", "r2168/vgmstream-linux.zip", "vgmstream-cli", "Tools/vgmstream/vgmstream-cli",
        3_545_186, "2DFDFDDDA68E0E36E62F20DC050A4E45F4BC3318C7EFEADF8A063DF646D57C84",
        7_780_232, "E736DA315053BF91796D01ECA18B54CBCC2D5B328EECDAF15786E7838251F581");

    public string Name { get; }
    public string Version { get; }
    public string Repository { get; }
    public int DownloadBytes { get; }
    public string RelativePath { get; }
    private readonly string url, member, archiveHash, executableHash;
    private readonly int executableBytes;
    private readonly bool zip;

    internal LinuxDecoderInstaller(string name, string version, string repository, string release, string member, string relativePath,
        int downloadBytes, string archiveHash, int executableBytes, string executableHash)
    {
        Name = name;
        Version = version;
        Repository = repository;
        DownloadBytes = downloadBytes;
        url = $"https://github.com/{repository}/releases/download/{release}";
        zip = release.EndsWith(".zip", StringComparison.Ordinal);
        RelativePath = relativePath;
        this.member = member;
        this.archiveHash = archiveHash;
        this.executableBytes = executableBytes;
        this.executableHash = executableHash;
    }

    /// <summary>Standalone previews have no saved tool path. Only trust a matching portable install.</summary>
    public async Task<string?> VerifiedPathAsync(string root, CancellationToken token)
    {
        string path = Path.GetFullPath(Path.Combine(root, RelativePath));
        if (!File.Exists(path) || new FileInfo(path).Length != executableBytes) return null;
        await using var file = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(file, token);
        return Convert.ToHexString(hash) == executableHash ? path : null;
    }

    public async Task<string> InstallAsync(string root, IProgress<int>? progress, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("These decoder downloads require Linux x64.");
        if (!zip && (!File.Exists("/usr/bin/tar") || !File.Exists("/usr/bin/xz")))
            throw new IOException("Install tar and xz (xz-utils on Ubuntu) or browse to an existing FFmpeg executable.");

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = Timeout.InfiniteTimeSpan };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            return await DownloadAsync(client, root, progress, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException($"The {Name} download timed out. Check your connection and try again.");
        }
    }

    internal async Task<string> DownloadAsync(HttpClient client, string root, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string directory = Path.GetFullPath(root);
        foreach (string part in RelativePath.Split('/')[..^1])
        {
            directory = Path.Combine(directory, part);
            if (Directory.Exists(directory)) continue;
            SoundBankWriter.CheckNewDestination(directory);
            Directory.CreateDirectory(directory);
        }
        string destination = Path.Combine(directory, Path.GetFileName(RelativePath));
        SoundBankWriter.CheckNewDestination(destination);
        string temp = Path.Combine(directory, $".reprise-{Guid.NewGuid():N}");
        string archive = temp + ".download";
        string executable = temp + ".tmp";
        try
        {
            using var initial = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            using var redirected = (int)initial.StatusCode is >= 300 and < 400
                ? await FollowRedirectAsync(client, initial.Headers.Location, token) : null;
            var response = redirected ?? initial;
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size != DownloadBytes)
                throw new InvalidDataException($"Unexpected {Name} download size. Nothing was installed.");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await CopyVerifiedAsync(input, archive, DownloadBytes, archiveHash, progress, token);
            token.ThrowIfCancellationRequested();
            if (zip)
            {
                using var package = ZipFile.OpenRead(archive);
                if (package.Entries.Count != 1 || package.GetEntry(member) is not { } entry || entry.Length != executableBytes)
                    throw new InvalidDataException($"Unexpected {Name} archive contents.");
                await using var content = entry.Open();
                await CopyVerifiedAsync(content, executable, executableBytes, executableHash, null, token);
            }
            else
            {
                await ExtractTarAsync(archive, executable, token);
            }
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            token.ThrowIfCancellationRequested();
            File.Move(executable, destination, overwrite: false);
            return destination;
        }
        finally
        {
            File.Delete(archive);
            File.Delete(executable);
        }
    }

    private static Task<HttpResponseMessage> FollowRedirectAsync(HttpClient client, Uri? location, CancellationToken token)
    {
        if (location is not { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
                IsDefaultPort: true, UserInfo: "" })
            throw new InvalidDataException("Unexpected GitHub download location.");
        return client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private async Task CopyVerifiedAsync(Stream input, string path, int expected, string digest,
        IProgress<int>? progress, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int total = 0, percent = -1;
        while (total <= expected)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, expected - total + 1)), token);
            if (read == 0) break;
            total += read;
            if (total > expected) break;
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            int current = (int)(total * 100L / expected);
            if (current == percent) continue;
            percent = current;
            progress?.Report(percent);
        }
        if (total != expected || Convert.ToHexString(hash.GetHashAndReset()) != digest)
            throw new InvalidDataException($"{Name} did not match the tested release. Nothing was installed.");
    }

    private async Task ExtractTarAsync(string archive, string executable, CancellationToken token)
    {
        // Send only the expected member to stdout. Never unpack archive paths onto the filesystem.
        var start = new ProcessStartInfo("/usr/bin/tar")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--extract", "--xz", "--to-stdout", "--file", archive, "--", member }
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        using var process = Process.Start(start) ?? throw new IOException("Could not start tar.");
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await CopyVerifiedAsync(process.StandardOutput.BaseStream, executable, executableBytes, executableHash, null, token);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new IOException($"Could not extract FFmpeg. {await errors}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}

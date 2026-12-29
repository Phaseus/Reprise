using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Reprise.Core;

public enum WemEncoder { Wav2Wem, WwiseConsole, NativeVorbis }

internal interface IAudioConversionTools
{
    Task DecodeAsync(string input, string pcm, int rate, int channels, long byteLimit, CancellationToken token);
    Task EncodeAsync(string work, string[] waves, string output, CancellationToken token);
}

/// <summary>Only runs explicitly configured local tools. A disposable project isolates authoring state.</summary>
internal sealed class AudioConversionTools(string ffmpeg, string encoderPath,
    WemEncoder encoder = WemEncoder.Wav2Wem) : IAudioConversionTools
{
    public Task DecodeAsync(string input, string pcm, int rate, int channels, long byteLimit, CancellationToken token)
    {
        string format = Path.GetExtension(input)[1..].ToLowerInvariant();
        return RunAsync(ffmpeg, Path.GetDirectoryName(pcm)!, [
            "-nostdin", "-v", "error", "-xerror", "-n", "-protocol_whitelist", "file",
            "-f", format, "-i", input, "-map", "0:a:0", "-c:a", "pcm_s16le",
            "-ar", rate.ToString(CultureInfo.InvariantCulture), "-ac", channels.ToString(CultureInfo.InvariantCulture),
            "-fs", byteLimit.ToString(CultureInfo.InvariantCulture), "-f", "s16le", pcm
        ], token);
    }

    public async Task EncodeAsync(string work, string[] waves, string output, CancellationToken token)
    {
        if (encoder is WemEncoder.Wav2Wem or WemEncoder.NativeVorbis)
        {
            // Windows is the target game platform, independent of the host.
            string folder = Directory.CreateDirectory(Path.Combine(output, "Windows")).FullName;
            foreach (string wave in waves)
            {
                token.ThrowIfCancellationRequested();
                string target = Path.Combine(folder, Path.GetFileNameWithoutExtension(wave) + ".wem");
                if (File.Exists(target))
                    throw new IOException($"Refusing to overwrite staged media: {target}");
                if (encoder == WemEncoder.NativeVorbis)
                {
                    string ogg = Path.ChangeExtension(wave, ".ogg");
                    await RunAsync(ffmpeg, work, [
                        "-nostdin", "-v", "error", "-xerror", "-n", "-protocol_whitelist", "file",
                        "-f", "wav", "-i", wave, "-map", "0:a:0", "-c:a", "libvorbis", "-q:a", "9",
                        "-f", "ogg", ogg
                    ], token);
                    await Task.Run(() => NativeVorbisWriter.Write(ogg, target, token), token);
                    continue;
                }
                await RunAsync(encoderPath, work, Wav2WemArguments(wave, target), token);
                if (!File.Exists(target))
                    throw new InvalidDataException($"wav2wem did not produce {Path.GetFileName(target)}. Check the installed CLI version.");
            }
            return;
        }
        if (encoder != WemEncoder.WwiseConsole)
            throw new ArgumentOutOfRangeException(nameof(encoder));
        string project = Path.Combine(work, "Encoder", "Encoder.wproj");
        string manifest = Path.Combine(work, "audio.wsources");
        var sources = new XElement("ExternalSourcesList", new XAttribute("SchemaVersion", 1),
            new XAttribute("Root", work), waves.Select(wave => new XElement("Source",
                new XAttribute("Path", Path.GetFileName(wave)), new XAttribute("Conversion", "Vorbis Quality High"))));
        sources.Save(manifest);
        await RunAsync(encoderPath, work, ["create-new-project", project, "--platform", "Windows"], token);
        await RunAsync(encoderPath, work, ["convert-external-source", project, "--platform", "Windows",
            "--source-file", manifest, "--output", output], token);
    }

    internal static string[] Wav2WemArguments(string wave, string target) => [wave, "-o", target];

    internal static async Task<string> RunAsync(string tool, string directory, string[] arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.GetFullPath(tool))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (!File.Exists(start.FileName))
            throw new FileNotFoundException($"Conversion tool not found. Check the executable path: {start.FileName}");
        foreach (string arg in arguments)
            start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"Cannot start {tool}: {ex.Message}", ex);
        }

        var stdout = ReadLogAsync(process.StandardOutput);
        var stderr = ReadLogAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            throw;
        }
        string log = $"{await stderr} {await stdout}".Trim();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"{Path.GetFileName(tool)} exited with {process.ExitCode}. {log}");
        return log;
    }

    // Drain both pipes concurrently even after reaching the diagnostic limit.
    private static async Task<string> ReadLogAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        char[] buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
            text.Append(buffer, 0, Math.Min(count, 4096 - text.Length));
        return text.ToString();
    }
}

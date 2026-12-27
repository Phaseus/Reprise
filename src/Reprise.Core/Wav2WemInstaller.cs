using System.Security.Cryptography;

namespace Reprise.Core;

/// <summary>Installs the tested Windows release without running it or replacing an existing tool.</summary>
public static class Wav2WemInstaller
{
    public const string Version = "v0.1";
    private const string Asset = $"https://github.com/pas2k/wav2wem/releases/download/{Version}/wav2wem.exe";
    // Update both pins only after testing a new release against the conversion pipeline.
    private const int Size = 5_059_072;
    private const string Digest = "5A10738A73D5451EDE6A526A7AA0BFE7F42B41FAFFE78C9B62EC9F223F91D736";

    public static async Task<string> InstallAsync(string applicationRoot, CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            return await DownloadAsync(client, applicationRoot, Size, Digest, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("The wav2wem download timed out. Check your connection and try again.");
        }
    }

    internal static async Task<string> DownloadAsync(HttpClient client, string applicationRoot,
        int expectedSize, string expectedHash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string tools = Path.Combine(Path.GetFullPath(applicationRoot), "Tools");
        string folder = Path.Combine(tools, "wav2wem");
        string destination = Path.Combine(folder, "wav2wem.exe");
        if (!Directory.Exists(tools)) SoundBankWriter.CheckNewDestination(tools);
        Directory.CreateDirectory(tools);
        if (!Directory.Exists(folder)) SoundBankWriter.CheckNewDestination(folder);
        Directory.CreateDirectory(folder);
        SoundBankWriter.CheckNewDestination(destination);

        using var initial = await client.GetAsync(Asset, HttpCompletionOption.ResponseHeadersRead, token);
        using var redirected = (int)initial.StatusCode is >= 300 and < 400
            ? await FetchAssetAsync(client, initial.Headers.Location, token) : null;
        var response = redirected ?? initial;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long size && size != expectedSize)
            throw new InvalidDataException("Unexpected wav2wem download size. Nothing was installed.");

        // Bound even chunked responses to one byte past the known executable size.
        await using var input = await response.Content.ReadAsStreamAsync(token);
        byte[] bytes = new byte[expectedSize + 1];
        int count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token);
        if (count != expectedSize || Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count))) != expectedHash)
            throw new InvalidDataException("The wav2wem download did not match the tested release. Nothing was installed.");

        string temp = Path.Combine(folder, $".wav2wem-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                created = true;
                await file.WriteAsync(bytes.AsMemory(0, count), token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: false);
            created = false;
            return destination;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    private static Task<HttpResponseMessage> FetchAssetAsync(HttpClient client, Uri? location, CancellationToken token)
    {
        if (location is not { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
            IsDefaultPort: true, UserInfo: "" })
            throw new InvalidDataException("GitHub returned an unexpected wav2wem download location.");
        return client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
    }
}

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace Reprise.Core.Tests;

public sealed class LinuxDecoderInstallerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Decoder-");
    private static readonly byte[] Tool = "synthetic executable"u8.ToArray();
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    public void Dispose() => root.Delete(true);

    private sealed class Handler(Func<Uri, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(send(request.RequestUri!));
    }

    private static byte[] Zip(string member = "decoder", byte[]? data = null)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry(member).Open();
            stream.Write(data ?? Tool);
        }
        return memory.ToArray();
    }

    private static LinuxDecoderInstaller Installer(byte[] zip) =>
        new("Test", "1", "test/project", "v1/file.zip", "decoder", "Tools/Test/decoder",
            zip.Length, Hash(zip), Tool.Length, Hash(Tool));

    [Fact]
    public async Task VerifiesBothFilesFollowsTrustedRedirectAndNeverOverwrites()
    {
        byte[] zip = Zip();
        var installer = Installer(zip);
        int requests = 0;
        using var client = new HttpClient(new Handler(uri =>
        {
            if (++requests == 1)
            {
                Assert.Equal("https://github.com/test/project/releases/download/v1/file.zip", uri.AbsoluteUri);
                return new(HttpStatusCode.Found) { Headers = { Location = new("https://release-assets.githubusercontent.com/file") } };
            }
            Assert.Equal("release-assets.githubusercontent.com", uri.Host);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        }));
        string path = await installer.DownloadAsync(client, root.FullName, null, default);
        Assert.Equal(Tool, File.ReadAllBytes(path));
        Assert.Equal(path, await installer.VerifiedPathAsync(root.FullName, default));
        if (OperatingSystem.IsLinux()) Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        File.WriteAllBytes(path, new byte[Tool.Length]);
        Assert.Null(await installer.VerifiedPathAsync(root.FullName, default));
        await Assert.ThrowsAsync<IOException>(() => installer.DownloadAsync(client, root.FullName, null, default));
        Assert.Equal(2, requests);
        Assert.Equal(new byte[Tool.Length], File.ReadAllBytes(path));
        Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("oversized")]
    [InlineData("truncated")]
    [InlineData("altered")]
    [InlineData("wrong-member")]
    [InlineData("wrong-binary")]
    public async Task RejectsBadDownloadsAndRemovesPartialFiles(string problem)
    {
        byte[] zip = problem switch
        {
            "wrong-member" => Zip("../decoder"),
            "wrong-binary" => Zip(data: new byte[Tool.Length]),
            _ => Zip()
        };
        byte[] response = problem switch
        {
            "oversized" => [.. zip, 0],
            "truncated" => zip[..^1],
            "altered" => new byte[zip.Length],
            _ => zip
        };
        using var client = new HttpClient(new Handler(_ =>
        {
            var content = new ByteArrayContent(response);
            content.Headers.ContentLength = null; // Exercise the streaming limit without a size header.
            return new(HttpStatusCode.OK) { Content = content };
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Installer(zip).DownloadAsync(client, root.FullName, null, default));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com.example.org/file")]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("/unexpected")]
    public async Task RejectsUntrustedRedirects(string location)
    {
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Installer(Zip()).DownloadAsync(client, root.FullName, null, default));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }

    private sealed class CancelProgress(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value) => source.Cancel();
    }

    [Fact]
    public async Task CancelDuringDownloadLeavesNoOutput()
    {
        var zip = Zip();
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Installer(zip).DownloadAsync(client, root.FullName, new CancelProgress(source), source.Token));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }
}

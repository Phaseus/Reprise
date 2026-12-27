using System.Net;
using System.Security.Cryptography;

namespace Reprise.Core.Tests;

public sealed class Wav2WemInstallerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Reprise-Installer-");
    private static readonly byte[] Fixture = "synthetic bytes"u8.ToArray();
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Fixture));
    public void Dispose() => root.Delete(true);

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request.RequestUri!));
    }

    private Task<string> Install(HttpClient client, CancellationToken token = default) =>
        Wav2WemInstaller.DownloadAsync(client, root.FullName, Fixture.Length, Digest, token);

    [Fact]
    public async Task FollowsGitHubAssetAndPreservesExistingEncoder()
    {
        int requests = 0;
        using var client = new HttpClient(new Handler(uri =>
        {
            if (++requests == 1)
            {
                Assert.Equal("https://github.com/pas2k/wav2wem/releases/download/v0.1/wav2wem.exe", uri.AbsoluteUri);
                return new(HttpStatusCode.Found) { Headers = { Location = new("https://release-assets.githubusercontent.com/test") } };
            }
            Assert.Equal("release-assets.githubusercontent.com", uri.Host);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Fixture) };
        }));
        string path = await Install(client);
        Assert.Equal(Path.Combine(root.FullName, "Tools", "wav2wem", "wav2wem.exe"), path);
        Assert.Equal(Fixture, File.ReadAllBytes(path));
        File.WriteAllText(path, "existing");
        await Assert.ThrowsAsync<IOException>(() => Install(client));
        Assert.Equal(2, requests);
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RejectsTruncatedAlteredAndOversizedResponses(int extra)
    {
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[Fixture.Length + extra])
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(client));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com.example.com/file")]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("/unknown")]
    public async Task RejectsUnexpectedRedirect(string location)
    {
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.Redirect)
        {
            Headers = { Location = new(location, UriKind.RelativeOrAbsolute) }
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(client));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task HandlesCancellationAndHttpErrors()
    {
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.NotFound)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(client, new CancellationToken(true)));
        await Assert.ThrowsAsync<HttpRequestException>(() => Install(client));
        Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
    }
}

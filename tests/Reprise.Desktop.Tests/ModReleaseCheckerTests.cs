using System.Net;

namespace Reprise.Desktop.Tests;

public sealed class ModReleaseCheckerTests
{
    [Theory]
    [InlineData("https://github.com/owner/mod")]
    [InlineData("https://www.github.com/owner/mod/releases/")]
    [InlineData("https://GITHUB.com/owner/mod/releases/tag/v1.0?token=private#test")]
    [InlineData("https://github.com/owner/mod/releases/latest")]
    [InlineData("https://github.com/owner/mod/releases/download/v1/test.pak")]
    public async Task OnlyQueriesFixedApiForRecognizedRepositories(string page)
    {
        var checker = Assert.IsType<ModReleaseChecker>(ModReleaseChecker.ForPage(page));
        Assert.Equal("https://github.com/owner/mod/releases/latest", checker.LatestPage.AbsoluteUri);
        using var client = new HttpClient(new Response("""{"tag_name":"v1.10","draft":false,"prerelease":false}"""));
        Assert.Contains("Newer version available", await checker.CheckAsync("1.9.9", default, client));
        Assert.Contains("Matches", await checker.CheckAsync("1.10.0", default, client));
        Assert.Contains("higher", await checker.CheckAsync("v2.0", default, client));
        Assert.Contains("manually", await checker.CheckAsync("Summer Edition", default, client));
        Assert.Contains("manually", await checker.CheckAsync("1.10-beta.1", default, client));
        Assert.Equal("Latest GitHub release · v1.10", await checker.CheckAsync(null, default, client));
    }

    [Theory]
    [InlineData("https://thunderstore.io.evil.test/package/Team/Audio/")]
    [InlineData("https://thunderstore.io/package/download/Team/Audio/1.0.0/")]
    [InlineData("https://thunderstore.io/c/game/p/Team/")]
    [InlineData("https://thunderstore.io/c/game/p/Team/Audio%2Fother/")]
    [InlineData("https://thunderstore.io/package/Team/Audio/bad/")]
    [InlineData("https://gamebanana.com/sounds/97594")]
    [InlineData("https://gamebanana.com/mods/0")]
    [InlineData("https://gamebanana.com/mods/99999999999999")]
    [InlineData("https://gamebanana.com/mods/123/files")]
    [InlineData("https://gamebanana.com.example.org/mods/123")]
    [InlineData("https://nexusmods.com/mods/1")]
    [InlineData("https://www.nexusmods.com/game/mods/1/files")]
    [InlineData("https://www.nexusmods.com/game/mods/-2")]
    [InlineData("https://www.nexusmods.com.evil.test/game/mods/3")]
    [InlineData("https://github.com.example.org/a/b")]
    [InlineData("https://github.com@other.example/a/b")]
    [InlineData("https://other.example@github.com/a/b")]
    [InlineData("http://github.com/a/b")]
    [InlineData("https://github.com:8888/a/b")]
    [InlineData("https://github.com/a/b/issues/1")]
    [InlineData("https://github.com/owner")]
    [InlineData("https://github.com/a/foo%2Fbar")]
    [InlineData("https://example.org/owner/mod/releases/latest")]
    public void UnsupportedPagesStayManual(string page) => Assert.Null(ModReleaseChecker.ForPage(page));

    [Theory]
    [InlineData("""{"tag_name":"v3","draft":true,"prerelease":false}""")]
    [InlineData("""{"tag_name":"v3","draft":false,"prerelease":true}""")]
    [InlineData("{}")]
    [InlineData("bad")]
    public async Task UnrecognizedReleasesCannotClaimAnUpdate(string json)
    {
        var checker = ModReleaseChecker.ForPage("https://github.com/owner/mod")!;
        using var client = new HttpClient(new Response(json));
        Assert.Contains("Could not", await checker.CheckAsync("1", default, client));
    }

    [Theory]
    [InlineData("https://www.gamebanana.com/mods/123/?private=yes#section")]
    [InlineData("https://gamebanana.com/mods/123")]
    public async Task GameBananaChecksOnlyMatchingCurrentMods(string page)
    {
        var checker = Assert.IsType<ModReleaseChecker>(ModReleaseChecker.ForPage(page));
        Assert.Equal("GameBanana", checker.Provider);
        Assert.False(checker.HasLatestPage);
        async Task<string> Check(string json)
        {
            using var client = new HttpClient(new GameBananaResponse(json));
            return await checker.CheckAsync("1.2", default, client);
        }
        Assert.Contains("Newer version", await Check("""{"_idRow":123,"_sVersion":"1.10","_bIsObsolete":false}"""));
        foreach (var invalid in new[]
        {
            """{"_idRow":124,"_sVersion":"2","_bIsObsolete":false}""",
            """{"_idRow":123,"_sVersion":"2","_bIsObsolete":true}""",
            """{"_idRow":123,"_sVersion":null,"_bIsObsolete":false}""",
            """{"_idRow":123,"_bIsObsolete":false}"""
        }) Assert.Contains("Could not verify", await Check(invalid));
    }

    [Theory]
    [InlineData("https://thunderstore.io/c/game-name/p/Team/Audio_Pack/?token=private#section")]
    [InlineData("https://thunderstore.io/c/game-name/p/Team/Audio_Pack/v/1.0.0/")]
    [InlineData("https://thunderstore.io/c/game-name/p/Team/Audio_Pack/versions")]
    [InlineData("https://thunderstore.io/package/Team/Audio_Pack")]
    [InlineData("https://www.thunderstore.io/package/Team/Audio_Pack/1.2.0/")]
    public async Task ThunderstoreUsesOnlyVerifiedActivePackageVersions(string page)
    {
        var checker = Assert.IsType<ModReleaseChecker>(ModReleaseChecker.ForPage(page));
        Assert.Equal("Thunderstore", checker.Provider);
        const string valid = """
            {"namespace":"Team","name":"Audio_Pack","is_deprecated":false,
             "latest":{"namespace":"Team","name":"Audio_Pack","is_active":true,"version_number":"1.10.0"}}
            """;
        async Task<string> Check(string json)
        {
            using var client = new HttpClient(new ThunderstoreResponse(json));
            return await checker.CheckAsync("1.9.0", default, client);
        }
        Assert.Contains("Newer version available", await Check(valid));
        foreach (string invalid in new[]
        {
            valid.Replace("Team", "Other"), valid.Replace("Audio_Pack", "Other"),
            valid.Replace("true", "false"), valid.Replace("false", "true"),
            valid.Replace("version_number", "unknown"), valid.Replace("latest", "unknown"), "{}"
        }) Assert.Contains("Could not verify", await Check(invalid));
    }

    private sealed class ThunderstoreResponse(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://thunderstore.io/api/experimental/package/Team/Audio_Pack/", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData("https://www.nexusmods.com/game1/mods/123?tab=files&private=yes")]
    [InlineData("https://nexusmods.com/games/game1/mods/123/")]
    [InlineData("https://www.curseforge.com/minecraft/mc-mods/example")]
    [InlineData("https://www.loverslab.com/files/file/123-example/")]
    [InlineData("https://ayakamods.com/mods/example.123/")]
    [InlineData("https://www.moddb.com/mods/example")]
    [InlineData("https://modrinth.com/mod/example")]
    public void OtherSitesRemainValidForManualUseOnly(string page)
    {
        var metadata = new Reprise.Core.ModMetadata(DownloadSource: page);
        metadata.Validate();
        Assert.Null(ModReleaseChecker.ForPage(metadata.DownloadSource));
    }

    private sealed class GameBananaResponse(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://gamebanana.com/apiv11/Mod/123?_csvProperties=_idRow,_sVersion,_bIsObsolete",
                request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private sealed class Response(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("https://api.github.com/repos/owner/mod/releases/latest", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}

namespace Reprise.Desktop.Tests;

public class ReleaseCheckerTests
{
    [Fact]
    public async Task HistoryIncludesOnlyStableChangesThroughTheOfferedVersion()
    {
        const string json = """
            [
              {"tag_name":"v1.1.0","body_text":"Already installed"},
              {"tag_name":"v1.2.0","body_text":" Tutorial ","body":"**Tutorial**"},
              {"tag_name":"v1.9.0","body":"Linux"},
              {"tag_name":"v1.4.0","draft":true},
              {"tag_name":"v1.5.0","prerelease":true},
              {"tag_name":"v1.6.0-beta"},
              {"tag_name":"v2.0.0"},
              {"tag_name":"v1.0.0"},
              {"tag_name":"Release-Build"},
              {"tag_name":"v1.8.0","body_text":" "}
            ]
            """;
        var latest = new ReleaseNote(new Version(1, 10, 0), "Latest");
        var history = await ReleaseChecker.ReadHistoryAsync(new Version(1, 1, 0, 0), latest,
            (_, _) => Task.FromResult(json), CancellationToken.None);
        Assert.True(history.Complete);
        Assert.Equal(new[] { "Latest", "Linux", "No release notes provided.", "Tutorial" },
            history.Notes.Select(n => n.Text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoryPreservesAvailableNotesAcrossPages(bool fail)
    {
        var latest = new ReleaseNote(new Version(1, 1, 2), "Latest");
        string first = System.Text.Json.JsonSerializer.Serialize(Enumerable.Repeat(
            new { tag_name = "v1.1.2", body_text = "Latest" }, 30));
        Task<string> Page(int page, CancellationToken _) => page switch
        {
            1 => Task.FromResult(first),
            2 when fail => throw new HttpRequestException(),
            2 => Task.FromResult("""[{"tag_name":"1.1.1","body_text":"Tutorial"}]"""),
            _ => throw new InvalidOperationException()
        };
        var history = await ReleaseChecker.ReadHistoryAsync(new Version(1, 1, 0), latest, Page, CancellationToken.None);
        Assert.Equal(!fail, history.Complete);
        Assert.Equal(latest, history.Notes[0]);
        Assert.Equal(fail ? 1 : 2, history.Notes.Length);
        if (!fail) Assert.Equal("Tutorial", history.Notes[1].Text);
    }

    private const string Release = """
        {"tag_name":"v1.10.0","assets":[
          {"name":"Reprise-v1.10.0-linux-x64.tar.gz"},
          {"name":"Reprise-win-x64.zip","browser_download_url":"file:///ignored"}
        ]}
        """;

    [Theory]
    [InlineData("win-x64", "Reprise-win-x64.zip")]
    [InlineData("linux-x64", "Reprise-v1.10.0-linux-x64.tar.gz")]
    public void SelectsOnlyThePlatformPackage(string platform, string file)
    {
        var result = ReleaseChecker.Evaluate(Release, new Version(1, 9, 0, 0), platform);
        Assert.True(result.Available);
        Assert.Equal($"https://github.com/Phaseus/Reprise/releases/download/v1.10.0/{file}", result.Download);
    }

    [Theory]
    [InlineData("win-x64", "Reprise-v1.2.2-win-x64.zip")]
    [InlineData("linux-x64", "Reprise-v1.2.2-linux-x64.tar.gz")]
    public void NumericTagMatchesPackagedArchivesAndStaysNumericInUrl(string platform, string file)
    {
        const string json = """
            {"tag_name":"1.2.2","assets":[
              {"name":"Reprise-v1.2.2-linux-x64.tar.gz"},
              {"name":"Reprise-v1.2.2-win-x64.zip"}
            ]}
            """;
        var result = ReleaseChecker.Evaluate(json, new Version(1, 2, 0, 0), platform);
        Assert.Equal($"https://github.com/Phaseus/Reprise/releases/download/1.2.2/{file}", result.Download);
    }

    [Theory]
    [InlineData("1.10.0.0")]
    [InlineData("2.0.0.0")]
    public void NeverOffersSameOrOlderVersions(string version)
    {
        var result = ReleaseChecker.Evaluate(Release, new Version(version), "win-x64");
        Assert.False(result.Available);
        Assert.Null(result.Download);
    }

    [Theory]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    public void MissingAssetStillOffersReleasePage(string platform)
    {
        var result = ReleaseChecker.Evaluate("""{"tag_name":"2.0.0","assets":[]}""", new Version(1, 0, 0), platform);
        Assert.True(result.Available);
        Assert.Null(result.Download);
    }

    [Theory]
    [InlineData("""{"tag_name":"v2.0.0","draft":true}""")]
    [InlineData("""{"tag_name":"v2.0.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"v2.0.0-rc1"}""")]
    [InlineData("""{"tag_name":"v2.0.0/other"}""")]
    [InlineData("{}")]
    public void RejectsUnrecognizedOrUnpublishedReleases(string json)
    {
        var result = ReleaseChecker.Evaluate(json, new Version(1, 0, 0), "win-x64");
        Assert.False(result.Available);
        Assert.Null(result.Download);
    }
}

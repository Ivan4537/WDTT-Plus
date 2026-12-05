using System.Net;
using System.Text;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ApplicationUpdatesTests
{
    private static string Release(int version, string name, string extras = "", string host = "https://github.com/Ivan4537/WDTT-Plus") => $$"""
        {"draft":false,"prerelease":false,"tag_name":"v{{version}}","html_url":"{{host}}/releases/tag/v{{version}}",
         "assets":[{"name":"{{name}}","state":"uploaded","size":100,"browser_download_url":"{{host}}/releases/download/v{{version}}/{{name}}"}]{{extras}}}
        """;
    [Fact] public void AndroidAndUnsignedDevelopmentAssetsAreNotWindowsUpdates()
    {
        string json = "[" + Release(21, "WDTT-Plus-v21-arm64-v8a-release.apk") + "," + Release(21, "TARVIS-21.0.0-x64-development.msi") + "]";
        Assert.Null(ApplicationUpdates.Select(Encoding.UTF8.GetBytes(json), new(20, 0, 0)));
    }
    [Fact] public void SelectsHighestVersionRegardlessOfOrderAndRefusesDowngrade()
    {
        byte[] json = Encoding.UTF8.GetBytes("[" + Release(22, "TARVIS-22.0.0-x64.msi") + "," + Release(21, "TARVIS-21.0.0-x64.msi") + "]");
        Assert.Equal(new Version(22, 0, 0), ApplicationUpdates.Select(json, new(20, 0, 0))!.Version);
        Assert.Null(ApplicationUpdates.Select(json, new(22, 0, 0)));
    }
    [Theory]
    [InlineData("draft")] [InlineData("prerelease")]
    public void ExcludesUnpublishedAndPrerelease(string field)
    {
        string release = Release(21, "TARVIS-21.0.0-x64.msi").Replace($"\"{field}\":false", $"\"{field}\":true");
        Assert.Null(ApplicationUpdates.Select(Encoding.UTF8.GetBytes("[" + release + "]"), new(20, 0, 0)));
    }
    [Fact] public void RefusesForeignRepositoryAndVersionMismatch()
    {
        string json = "[" + Release(21, "TARVIS-21.0.0-x64.msi", host: "https://github.com/foreign/project") + "," + Release(21, "TARVIS-22.0.0-x64.msi") + "]";
        Assert.Null(ApplicationUpdates.Select(Encoding.UTF8.GetBytes(json), new(20, 0, 0)));
    }
    private static string PatchRelease(string tag, string[] names, bool prerelease = false) => System.Text.Json.JsonSerializer.Serialize(new
    {
        draft = false, prerelease, tag_name = tag, html_url = ApplicationUpdates.Releases + "/tag/" + tag,
        assets = names.Select(name => new { name, state = "uploaded", size = 100, browser_download_url = $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/{name}" })
    });
    private static ApplicationUpdate? SelectRelease(string json, bool beta = false, Version? installed = null)
        => ApplicationUpdates.Select(Encoding.UTF8.GetBytes("[" + json + "]"), installed ?? new(20, 0, 3), beta);
    [Fact] public void PatchUpdatePrefersStandaloneExeRegardlessOfAssetOrder()
    {
        string[] assets = ["TARVIS-20.0.4-x64.msi", "TARVIS-20.0.4-x64-setup.exe"];
        foreach (string[] order in new[] { assets, assets.Reverse().ToArray() })
        {
            var update = SelectRelease(PatchRelease("v20.0.4", order))!;
            Assert.Equal(new Version(20, 0, 4), update.Version); Assert.True(update.IsSetup);
            Assert.EndsWith("-setup.exe", update.Download.AbsoluteUri);
        }
    }
    [Fact] public void BetaRequiresExplicitChannelAndExactlyMatchingTagAndName()
    {
        string json = PatchRelease("v20.0.4-beta.4", ["TARVIS-20.0.4-x64-beta.4-setup.exe"], true);
        Assert.Null(SelectRelease(json)); var update = SelectRelease(json, beta: true)!;
        Assert.Equal("20.0.4-beta.4", update.DisplayVersion); Assert.True(update.IsSetup);
        Assert.Null(SelectRelease(json.Replace("x64-beta.4-setup", "x64-beta.5-setup"), beta: true));
        Assert.Null(SelectRelease(json.Replace("\"prerelease\":true", "\"prerelease\":false"), beta: true));
    }
    [Fact] public void SameMsiVersionIsNeverOfferedEvenWithNewBetaLabel()
    {
        var json = PatchRelease("v20.0.3-beta.4", ["TARVIS-20.0.3-x64-beta.4-setup.exe"], true);
        Assert.Null(SelectRelease(json, beta: true));
    }
    [Fact] public void StableWinsOverBetaAtSameVersionAndNewestBetaWinsOtherwise()
    {
        string stable = PatchRelease("v20.0.4", ["TARVIS-20.0.4-x64.msi"]);
        string beta = PatchRelease("v20.0.4-beta.4", ["TARVIS-20.0.4-x64-beta.4-setup.exe"], true);
        foreach (string json in new[] { stable + "," + beta, beta + "," + stable }) Assert.Empty(SelectRelease(json, beta: true)!.Label);
        string next = PatchRelease("v20.0.4-beta.5", ["TARVIS-20.0.4-x64-beta.5-setup.exe"], true);
        Assert.Equal("beta.5", SelectRelease(next + "," + beta, beta: true)!.Label);
    }
    [Fact] public void ForeignDownloadsDraftsDuplicatesAndOversizedAssetsAreRefused()
    {
        const string file = "TARVIS-20.0.4-x64-setup.exe";
        string json = PatchRelease("v20.0.4", [file]);
        Assert.Null(SelectRelease(json.Replace("github.com/Ivan4537/WDTT-Plus/releases/download", "foreign.example/releases/download")));
        Assert.Null(SelectRelease(json.Replace("\"draft\":false", "\"draft\":true")));
        Assert.Null(SelectRelease(json.Replace("\"size\":100", "\"size\":1073741825")));
        Assert.Null(SelectRelease(PatchRelease("v20.0.4", [file, file])));
    }
    [Theory]
    [InlineData("sha256:", false)]
    [InlineData("sha512:", false)]
    [InlineData("valid", true)]
    [InlineData("uppercase", false)]
    public void ReleaseDigestIsOptionalForManualLinkAndStrictForDownloader(string format, bool usable)
    {
        string digest = format switch { "valid" => "sha256:" + new string('a', 64), "uppercase" => "sha256:" + new string('A', 64), _ => format };
        string json = PatchRelease("v20.0.4", ["TARVIS-20.0.4-x64-setup.exe"]).Replace("\"size\":100", $"\"size\":100,\"digest\":\"{digest}\"");
        var update = SelectRelease(json)!;
        Assert.Equal(usable ? new string('a', 64) : "", update.Sha256);
        Assert.Equal(usable, ApplicationUpdateTransaction.CanDownload(update, new(20, 0, 3)));
    }
    [Theory]
    [InlineData("v020.0.4")]
    [InlineData("v20.00.4")]
    [InlineData("v20.0.04")]
    [InlineData("v256.0.4")]
    [InlineData("v20.256.4")]
    [InlineData("v20.0.65536")]
    [InlineData("v20.0.4-beta.04")]
    public void NoncanonicalTagsAreNotUpdates(string tag)
    { Assert.Null(SelectRelease(PatchRelease(tag, ["TARVIS-20.0.4-x64-setup.exe"]), beta: true)); }
    [Fact]
    public void FutureWindowsReleasesUseSelectedChannelAndIgnoreAndroidEvenWithHigherTag()
    {
        string stable = PatchRelease("windows-v21.0.1", ["TARVIS-21.0.1-x64-setup.exe"]);
        string beta = PatchRelease("windows-v21.0.2-beta.1", ["TARVIS-21.0.2-x64-beta.1-setup.exe"], true);
        string android = Release(99, "WDTT-Plus-v99-arm64-v8a-release.apk");
        string json = "[" + beta + "," + android + "," + stable + "]";
        Assert.Equal("21.0.1", ApplicationUpdates.Select(Encoding.UTF8.GetBytes(json), new(21, 0, 0))!.DisplayVersion);
        Assert.Equal("21.0.2-beta.1", ApplicationUpdates.Select(Encoding.UTF8.GetBytes(json), new(21, 0, 0), true)!.DisplayVersion);
        Assert.Null(ApplicationUpdates.Select(Encoding.UTF8.GetBytes(json), new(21, 0, 2), true));
    }

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent("[]") });
    }
    [Fact] public async Task RateLimitIsFailureNotNoUpdate()
    {
        using var http = new HttpClient(new Handler(HttpStatusCode.Forbidden));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ApplicationUpdates(http).CheckAsync(new(20, 0, 0)));
    }
}

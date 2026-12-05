using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class SignedUpdateManifestTests : IDisposable
{
    // Ephemeral fixture key, never a production release key. Installers are never executed.
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] package = Encoding.UTF8.GetBytes("MZ isolated setup fixture, not executable");
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-signed-update-" + Guid.NewGuid().ToString("N"));
    private static readonly Version Installed = new(20, 0, 7);
    private IReadOnlyDictionary<string, string> Keys => new Dictionary<string, string> { ["fixture"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) };
    private ApplicationUpdate Candidate(string label = "")
    {
        string tag = "windows-v20.0.8" + (label.Length > 0 ? "-" + label : "");
        string url = $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/";
        return new(new(20, 0, 8), new(ApplicationUpdates.Releases + "/tag/" + tag),
            new(url + "TARVIS-20.0.8-x64" + (label.Length > 0 ? "-" + label : "") + "-setup.exe"),
            package.Length, label, true, ManifestUrl: url + SignedUpdateManifest.FileName);
    }
    private JsonObject Payload(ApplicationUpdate update) => new()
    {
        ["format"] = 1, ["product"] = "TARVIS", ["platform"] = "windows-x64", ["version"] = update.DisplayVersion,
        ["channel"] = update.Label.Length > 0 ? "beta" : "stable", ["tag"] = ApplicationUpdates.ReleaseTag(update),
        ["url"] = update.Download.AbsoluteUri, ["bytes"] = update.Bytes,
        ["sha256"] = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant()
    };
    private byte[] Sign(byte[] payload) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        format = 1, key_id = "fixture", payload = Convert.ToBase64String(payload),
        signature = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
    });
    private byte[] Sign(ApplicationUpdate candidate) => Sign(Encoding.UTF8.GetBytes(Payload(candidate).ToJsonString()));
    private ApplicationUpdate Authenticated() { var update = Candidate(); return SignedUpdateManifest.Authenticate(Sign(update), update, Keys); }
    private byte[] Releases(ApplicationUpdate candidate, int manifests = 1, string? manifestUrl = null) => JsonSerializer.SerializeToUtf8Bytes(new[] { new
    {
        draft = false, prerelease = candidate.Label.Length > 0, tag_name = ApplicationUpdates.ReleaseTag(candidate), html_url = candidate.Release.AbsoluteUri,
        assets = new[] { new { name = Path.GetFileName(candidate.Download.AbsolutePath), state = "uploaded", size = candidate.Bytes, browser_download_url = candidate.Download.AbsoluteUri } }
            .Concat(Enumerable.Range(0, manifests).Select(_ => new { name = SignedUpdateManifest.FileName, state = "uploaded", size = 1000L, browser_download_url = manifestUrl ?? candidate.ManifestUrl }))
    } });
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; token.ThrowIfCancellationRequested(); return Task.FromResult(respond(request)); }
    }
    private static HttpResponseMessage Ok(HttpRequestMessage request, byte[] bytes) => new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(bytes) };
    [Theory] [InlineData("")] [InlineData("beta.9")]
    public async Task GitHubDiscoveryAuthenticatesWindowsTagAndChannel(string label)
    {
        var update = Candidate(label); byte[] signed = Sign(update);
        using var http = new HttpClient(new Handler(request => Ok(request, request.RequestUri!.AbsoluteUri == ApplicationUpdates.Endpoint ? Releases(update) : signed)));
        var found = await new ApplicationUpdates(http, Keys).CheckAsync(Installed, includePrereleases: label.Length > 0);
        Assert.NotNull(found); Assert.Equal(update.DisplayVersion, found.DisplayVersion); Assert.Equal(64, found.Sha256.Length);
        Assert.Equal(Encoding.UTF8.GetString(signed), found.SignedManifest); Assert.True(ApplicationUpdateTransaction.CanDownload(found, Installed));
        Assert.False(ApplicationUpdateTransaction.CanDownload(found, found.Version));
        Assert.False(ApplicationUpdateTransaction.CanDownload(found, new Version(20, 0, 9)));
    }
    [Fact] public async Task DiscoveryWithoutAuthenticatedMetadataOffersOnlyManualFallback()
    {
        var candidate = Candidate();
        foreach (byte[] json in new[] { Releases(candidate, 0), Releases(candidate, 2), Releases(candidate, manifestUrl: "https://foreign.example/windows-update.json") })
        {
            var handler = new Handler(request => Ok(request, json)); using var http = new HttpClient(handler);
            var update = await new ApplicationUpdates(http, Keys).CheckAsync(Installed);
            Assert.NotNull(update); Assert.Empty(update.SignedManifest); Assert.Empty(update.ManifestUrl);
            Assert.False(ApplicationUpdateTransaction.CanDownload(update, Installed)); Assert.Equal(1, handler.Calls);
        }
    }
    [Fact] public async Task InvalidPublishedSignatureIsAnErrorNotAnUnauthenticatedFallback()
    {
        var update = Candidate(); var outer = JsonNode.Parse(Sign(update))!.AsObject(); outer["key_id"] = "unknown";
        using var http = new HttpClient(new Handler(request => Ok(request, request.RequestUri!.AbsoluteUri == ApplicationUpdates.Endpoint ? Releases(update) : Encoding.UTF8.GetBytes(outer.ToJsonString()))));
        await Assert.ThrowsAsync<UpdatePackageException>(() => new ApplicationUpdates(http, Keys).CheckAsync(Installed));
    }
    [Theory] [InlineData("product")] [InlineData("platform")] [InlineData("version")] [InlineData("channel")]
    [InlineData("tag")] [InlineData("url")] [InlineData("bytes")] [InlineData("sha256")] [InlineData("format")]
    public void EvenValidSignatureCannotChangeBoundReleaseFields(string field)
    {
        var update = Candidate(); var payload = Payload(update);
        if (field is "bytes" or "format") payload[field] = 0; else payload[field] = "wrong";
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Sign(Encoding.UTF8.GetBytes(payload.ToJsonString())), update, Keys));
    }
    [Fact] public void PayloadTamperingWrongKeyAndGitHubDigestMismatchAreRejected()
    {
        var update = Candidate(); var outer = JsonNode.Parse(Sign(update))!.AsObject();
        outer["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload(update).ToJsonString() + " "));
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Encoding.UTF8.GetBytes(outer.ToJsonString()), update, Keys));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Sign(update), update,
            new Dictionary<string, string> { ["fixture"] = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()) }));
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Sign(update), update with { Sha256 = new string('0', 64) }, Keys));
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Sign(update), update)); // Fixture not pinned in production.
    }
    [Fact] public void UnknownDuplicateAndOversizedFieldsAreRejected()
    {
        var update = Candidate(); string payload = Payload(update).ToJsonString();
        foreach (string changed in new[] { payload.Insert(1, "\"extra\":1,"), payload.Insert(1, "\"format\":1,") })
            Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Sign(Encoding.UTF8.GetBytes(changed)), update, Keys));
        string outer = Encoding.UTF8.GetString(Sign(update));
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(Encoding.UTF8.GetBytes(outer.Insert(1, "\"format\":1,")), update, Keys));
        Assert.Throws<UpdatePackageException>(() => SignedUpdateManifest.Authenticate(new byte[SignedUpdateManifest.MaxBytes + 1], update, Keys));
    }
    [Fact] public async Task SignedPackageSurvivesRestartAndIsRecheckedBeforeExplicitInstall()
    {
        var update = Authenticated(); using var http = new HttpClient(new Handler(request => Ok(request, package)));
        var values = new List<ApplicationUpdateProgress>(); var progress = new InlineProgress(values.Add);
        var tx = new ApplicationUpdateTransaction(root, http, new SignedManifestUpdateVerifier(Keys));
        Assert.Equal("ready", (await tx.DownloadAsync(update, Installed, detail: progress)).Phase);
        Assert.Equal(0, values[0].DownloadedBytes); Assert.Equal(100, values[^1].Percent); Assert.Equal("verifying", values[^1].Phase);
        var restarted = new ApplicationUpdateTransaction(root, http, new SignedManifestUpdateVerifier(Keys));
        Assert.Equal(update.SignedManifest, restarted.Recover(Installed)!.Update.SignedManifest);
        int launches = 0; Assert.Equal(0, await restarted.InstallAsync(Installed, _ => { launches++; return Task.FromResult(0); }));
        Assert.Equal(1, launches); Assert.Equal("restart_required", restarted.Recover(Installed)!.Phase);
    }
    [Fact] public async Task TamperedJournalSignatureCannotLaunchPreviouslyDownloadedPackage()
    {
        var update = Authenticated(); using var http = new HttpClient(new Handler(request => Ok(request, package)));
        var tx = new ApplicationUpdateTransaction(root, http, new SignedManifestUpdateVerifier(Keys)); await tx.DownloadAsync(update, Installed);
        var outer = JsonNode.Parse(update.SignedManifest)!.AsObject(); outer["key_id"] = "untrusted";
        File.WriteAllText(Path.Combine(root, "journal.json"), JsonSerializer.Serialize(new PendingApplicationUpdate(update with { SignedManifest = outer.ToJsonString() }, "ready")));
        int launches = 0; await Assert.ThrowsAsync<UpdatePackageException>(() => tx.InstallAsync(Installed, _ => { launches++; return Task.FromResult(0); }));
        Assert.Equal(0, launches);
    }
    [Fact] public async Task MutatedFileIsRejectedAfterDownloadAndAfterRestart()
    {
        var update = Authenticated(); byte[] changed = (byte[])package.Clone(); changed[2] ^= 1;
        using var http = new HttpClient(new Handler(request => Ok(request, changed)));
        var tx = new ApplicationUpdateTransaction(root, http, new SignedManifestUpdateVerifier(Keys));
        await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(update, Installed));
        Assert.False(File.Exists(Path.Combine(root, "update-setup.exe")));
        Directory.CreateDirectory(root); File.WriteAllBytes(Path.Combine(root, "update-setup.exe"), changed);
        await Assert.ThrowsAsync<UpdatePackageException>(() => new SignedManifestUpdateVerifier(Keys).VerifyAsync(Path.Combine(root, "update-setup.exe"), update, default));
    }
    [Theory] [InlineData("foreign")] [InlineData("oversized")] [InlineData("encoding")]
    public async Task UntrustedManifestTransportIsRejected(string kind)
    {
        var update = Candidate();
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == ApplicationUpdates.Endpoint) return Ok(request, Releases(update));
            if (kind == "foreign") { var response = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = request }; response.Headers.Location = new("https://foreign.example/windows-update.json"); return response; }
            var result = Ok(request, kind == "oversized" ? new byte[SignedUpdateManifest.MaxBytes + 1] : Sign(update));
            if (kind == "encoding") result.Content.Headers.ContentEncoding.Add("gzip"); return result;
        }));
        await Assert.ThrowsAsync<UpdatePackageException>(() => new ApplicationUpdates(http, Keys).CheckAsync(Installed));
    }
    private sealed class InlineProgress(Action<ApplicationUpdateProgress> report) : IProgress<ApplicationUpdateProgress>
    { public void Report(ApplicationUpdateProgress value) => report(value); }
    public void Dispose() { key.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}

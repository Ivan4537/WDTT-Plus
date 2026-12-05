using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ApplicationUpdateTransactionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] bytes = Encoding.UTF8.GetBytes("isolated installer test fixture; never executed");
    private static readonly Version Installed = new(20, 0, 4);
    private ApplicationUpdate Update => new(new(20, 0, 5),
        new(ApplicationUpdates.Releases + "/tag/v20.0.5-beta.5"),
        new("https://github.com/Ivan4537/WDTT-Plus/releases/download/v20.0.5-beta.5/TARVIS-20.0.5-x64-beta.5-setup.exe"),
        bytes.Length, "beta.5", true, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    private sealed class Verifier : IUpdatePackageVerifier
    {
        public int Calls; public bool Reject; public Action<string>? Inspect;
        public Task VerifyAsync(string path, ApplicationUpdate update, CancellationToken token)
        {
            Calls++; token.ThrowIfCancellationRequested(); Inspect?.Invoke(path);
            if (Reject) throw new UpdatePackageException("fixture signature rejected");
            return Task.CompletedTask;
        }
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; return response(request, token); }
    }
    private ApplicationUpdateTransaction Transaction(Verifier verifier, out HttpClient http, Handler? handler = null)
    {
        http = new HttpClient(handler ?? new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { RequestMessage = request, Content = new ByteArrayContent(bytes) })));
        return new(root, http, verifier);
    }
    private void Journal(string phase, ApplicationUpdate? update = null)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "journal.json"), JsonSerializer.Serialize(new PendingApplicationUpdate(update ?? Update, phase)));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact] public async Task DownloadDoesNotInstallAndRechecksBeforeExplicitInstallation()
    {
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http); using (http)
        {
            Assert.Equal("ready", (await tx.DownloadAsync(Update, Installed)).Phase);
            Assert.Equal(1, verifier.Calls); Assert.Equal("ready", tx.Recover(Installed)!.Phase);
            int launches = 0;
            Assert.Equal(0, await tx.InstallAsync(Installed, path => { launches++; Assert.Equal(bytes, File.ReadAllBytes(path)); return Task.FromResult(0); }));
            Assert.Equal(1, launches); Assert.Equal(2, verifier.Calls);
            Assert.Equal("restart_required", tx.Recover(Installed)!.Phase);
            Assert.Null(tx.Recover(Update.Version)); Assert.False(File.Exists(Path.Combine(root, "update-setup.exe")));
        }
    }
    [Theory] [InlineData(1602)] [InlineData(1603)] [InlineData(3010)]
    public async Task InstallerExitCodeIsPreservedAndNoAutomaticRetryOccurs(int code)
    {
        var tx = Transaction(new Verifier(), out var http); using (http)
        {
            await tx.DownloadAsync(Update, Installed); int launches = 0;
            Assert.Equal(code, await tx.InstallAsync(Installed, _ => { launches++; return Task.FromResult(code); }));
            var pending = tx.Recover(Installed)!; Assert.Equal(code, pending.InstallerExitCode);
            Assert.Equal(code == 3010 ? "restart_required" : "ready", pending.Phase); Assert.Equal(1, launches);
        }
    }
    [Fact] public async Task LaunchFailureLeavesPackageReadyForExplicitRetry()
    {
        var tx = Transaction(new Verifier(), out var http); using (http)
        {
            await tx.DownloadAsync(Update, Installed);
            await Assert.ThrowsAsync<IOException>(() => tx.InstallAsync(Installed, _ => throw new IOException("fixture")));
            Assert.Equal("ready", tx.Recover(Installed)!.Phase);
        }
    }
    [Fact] public async Task ModificationAfterDownloadPreventsSignatureCheckAndLaunch()
    {
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http); using (http)
        {
            await tx.DownloadAsync(Update, Installed);
            File.WriteAllBytes(Path.Combine(root, "update-setup.exe"), new byte[bytes.Length]);
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.InstallAsync(Installed, _ => throw new Exception("must not launch")));
            Assert.Equal(1, verifier.Calls);
        }
    }
    [Fact] public async Task UntrustedSignatureRemovesDownloadedPackage()
    {
        var tx = Transaction(new Verifier { Reject = true }, out var http); using (http)
        {
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
            Assert.False(File.Exists(Path.Combine(root, "update-setup.exe"))); Assert.Null(tx.Recover(Installed));
        }
    }
    [Fact] public async Task PublisherMustBeReverifiedWhenResumingPreviouslyAcceptedPackage()
    {
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http); using (http)
        {
            await tx.DownloadAsync(Update, Installed); verifier.Reject = true;
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.InstallAsync(Installed, _ => throw new Exception("must not launch")));
            Assert.Equal(2, verifier.Calls);
        }
    }
    [Fact] public async Task VerificationAndInstallerHoldFileAgainstWrites()
    {
        void Inspect(string path)
        {
            Assert.Throws<IOException>(() => { using var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None); });
        }
        var verifier = new Verifier { Inspect = Inspect }; var tx = Transaction(verifier, out var http); using (http)
        {
            await tx.DownloadAsync(Update, Installed);
            await tx.InstallAsync(Installed, path => { Inspect(path); return Task.FromResult(1602); });
        }
    }
    [Theory] [InlineData("downloading")] [InlineData("installing")]
    public void CrashRecoveryNeverLaunchesInstallerOrUsesIncompleteDownload(string phase)
    {
        Journal(phase); File.WriteAllBytes(Path.Combine(root, "update-setup.exe"), bytes);
        File.WriteAllBytes(Path.Combine(root, "download.part"), bytes);
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http); using (http)
        {
            var result = tx.Recover(Installed); Assert.Equal(0, verifier.Calls);
            if (phase == "downloading") { Assert.Null(result); Assert.False(File.Exists(Path.Combine(root, "download.part"))); Assert.False(File.Exists(Path.Combine(root, "update-setup.exe"))); }
            else Assert.Equal("install_interrupted", result!.Phase);
        }
    }
    [Fact] public async Task RecoveredInstallerRequiresExplicitReverification()
    {
        Journal("installing"); File.WriteAllBytes(Path.Combine(root, "update-setup.exe"), bytes);
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http); using (http)
        {
            Assert.Equal("install_interrupted", tx.Recover(Installed)!.Phase);
            Assert.Equal(1602, await tx.InstallAsync(Installed, _ => Task.FromResult(1602))); Assert.Equal(1, verifier.Calls);
        }
    }
    [Theory] [InlineData(-1)] [InlineData(1)]
    public async Task TruncatedAndOversizedBodiesAreRejected(int delta)
    {
        var handler = new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { RequestMessage = request, Content = new ByteArrayContent(new byte[bytes.Length + delta]) }));
        var verifier = new Verifier(); var tx = Transaction(verifier, out var http, handler); using (http)
        {
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
            Assert.Equal(0, verifier.Calls); Assert.False(File.Exists(Path.Combine(root, "download.part")));
        }
    }
    [Fact] public async Task MatchingSizeWithWrongDigestIsRejected()
    {
        var tx = Transaction(new Verifier(), out var http); using (http)
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update with { Sha256 = new string('0', 64) }, Installed));
    }
    private sealed class ChunkedContent(byte[] contents) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(contents).AsTask();
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(contents));
    }
    [Theory] [InlineData(-1)] [InlineData(0)] [InlineData(1)]
    public async Task BodyLimitAppliesWithoutContentLength(int delta)
    {
        byte[] body = delta == 0 ? bytes : new byte[bytes.Length + delta];
        var handler = new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { RequestMessage = request, Content = new ChunkedContent(body) }));
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        {
            if (delta == 0) Assert.Equal("ready", (await tx.DownloadAsync(Update, Installed)).Phase);
            else await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
        }
    }
    [Fact] public async Task EncodedContentIsRejected()
    {
        var handler = new Handler((request, _) =>
        {
            var content = new ByteArrayContent(bytes); content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content });
        });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
    }
    [Fact] public async Task ApprovedGithubAssetRedirectIsFollowedWithoutPersistingSignedUrl()
    {
        var handler = new Handler((request, _) =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = request };
                redirect.Headers.Location = new("https://release-assets.githubusercontent.com/path?fixtureSignedToken=private");
                return Task.FromResult(redirect);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(bytes) });
        });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        { await tx.DownloadAsync(Update, Installed); Assert.Equal(2, handler.Calls); Assert.DoesNotContain("fixtureSignedToken", File.ReadAllText(Path.Combine(root, "journal.json"))); }
    }
    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/a")]
    [InlineData("https://foreign.example/a")]
    [InlineData("https://release-assets.githubusercontent.com:444/a")]
    [InlineData("https://user@release-assets.githubusercontent.com/a")]
    [InlineData("/relative")]
    [InlineData("https://release-assets.githubusercontent.com/a#fragment")]
    public async Task UnsafeRedirectIsRejectedBeforeFollowingIt(string location)
    {
        var handler = new Handler((request, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = request };
            redirect.Headers.Location = new(location, UriKind.RelativeOrAbsolute); return Task.FromResult(redirect);
        });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        { await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed)); Assert.Equal(1, handler.Calls); }
    }
    [Fact] public async Task RedirectLoopHasBoundedRequests()
    {
        var handler = new Handler((request, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = request };
            redirect.Headers.Location = new("https://release-assets.githubusercontent.com/loop"); return Task.FromResult(redirect);
        });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        { await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed)); Assert.Equal(4, handler.Calls); }
    }
    [Fact] public async Task SilentHttpClientRedirectIsRejected()
    {
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { RequestMessage = new(HttpMethod.Get, "https://foreign.example/a"), Content = new ByteArrayContent(bytes) }));
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
    }
    [Theory] [InlineData(206)] [InlineData(403)] [InlineData(404)] [InlineData(500)]
    public async Task FailedOrPartialResponseNeverBecomesInstaller(int status)
    {
        var handler = new Handler((request, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { RequestMessage = request }));
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
            await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(Update, Installed));
    }
    [Fact] public async Task CancellationDoesNotLeaveRunnablePartialFile()
    {
        var handler = new Handler(async (_, token) => { await Task.Delay(Timeout.InfiniteTimeSpan, token); throw new Exception(); });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tx.DownloadAsync(Update, Installed, token: cancel.Token));
            Assert.Null(tx.Recover(Installed)); Assert.False(File.Exists(Path.Combine(root, "download.part")));
        }
    }
    [Fact] public async Task ConcurrentWindowCannotDiscardActiveDownload()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (request, token) =>
        { entered.SetResult(); await release.Task.WaitAsync(token); return new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(bytes) }; });
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        {
            var download = tx.DownloadAsync(Update, Installed); await entered.Task;
            try { Assert.Throws<UpdatePackageException>(() => tx.Discard()); }
            finally { release.SetResult(); await download; }
        }
    }
    [Fact] public async Task DowngradeOrInvalidCandidateIsRejectedBeforeHttpRequest()
    {
        var handler = new Handler((_, _) => throw new Exception("must not send"));
        var tx = Transaction(new Verifier(), out var http, handler); using (http)
        {
            ApplicationUpdate[] rejected = [Update with { Version = Installed }, Update with { Sha256 = "" }, Update with { IsSetup = false },
                Update with { Download = new("https://foreign.example/setup.exe") }, Update with { Label = "development" }, Update with { Bytes = 1073741825 },
                Update with { Download = new("/relative", UriKind.Relative) }, Update with { Release = new("/relative", UriKind.Relative) },
                Update with { Version = new(20, 0, 5, 0) }];
            foreach (var candidate in rejected) await Assert.ThrowsAsync<UpdatePackageException>(() => tx.DownloadAsync(candidate, Installed));
            Assert.Equal(0, handler.Calls);
        }
    }
    [Theory] [InlineData("{broken")] [InlineData("{\"unexpected\":true}")]
    public void DamagedJournalDoesNotLaunchOrDeleteUnrelatedFiles(string contents)
    {
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "journal.json"), contents);
        File.WriteAllText(Path.Combine(root, "profiles.dpapi"), "unrelated fixture");
        var tx = Transaction(new Verifier(), out var http); using (http)
        { Assert.Throws<UpdatePackageException>(() => tx.Recover(Installed)); tx.Discard(); Assert.True(File.Exists(Path.Combine(root, "profiles.dpapi"))); }
    }
    [Fact] public void JournalCannotSupplyForeignDownloadsOrExecutablePaths()
    {
        Journal("ready", Update with { Download = new("https://foreign.example/a") });
        var tx = Transaction(new Verifier(), out var http); using (http)
            Assert.Throws<UpdatePackageException>(() => tx.Recover(Installed));
    }
    [Fact] public void ReparsePointPackageIsRejectedWithoutFollowingIt()
    {
        if (OperatingSystem.IsWindows()) return; // Native Windows fixture checks ACLs separately.
        Directory.CreateDirectory(root); string outside = root + "-outside"; File.WriteAllBytes(outside, bytes);
        try
        {
            File.CreateSymbolicLink(Path.Combine(root, "update-setup.exe"), outside);
            var tx = Transaction(new Verifier(), out var http); using (http) Assert.Throws<UpdatePackageException>(() => tx.Discard());
            Assert.Equal(bytes, File.ReadAllBytes(outside));
        }
        finally { File.Delete(Path.Combine(root, "update-setup.exe")); File.Delete(outside); }
    }
}

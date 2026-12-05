using System.Net;
using System.Security.Cryptography;
using System.Text;
using Tarvis.Setup;

namespace Tarvis.Core.Tests;

public sealed class WebViewDownloadTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-webview-tests-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] payload = Encoding.UTF8.GetBytes(new string('x', 131079));
    private WebViewArtifact Artifact => new(new("https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/fixture/MicrosoftEdgeWebView2RuntimeInstallerX64.exe"),
        payload.Length, Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
    private string Destination => Path.Combine(root, "runtime.exe");
    public WebViewDownloadTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; return callback(request, token); }
    }

    // Без Content-Length и с управляемым обрывом/ожиданием сети.
    private sealed class Body(byte[] payload, Action<int>? read = null, bool interrupt = false, bool stall = false) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (stall) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            token.ThrowIfCancellationRequested();
            if (interrupt && position > 0) throw new IOException("fixture connection interrupted");
            int count = Math.Min(1024, Math.Min(buffer.Length, payload.Length - position));
            payload.AsMemory(position, count).CopyTo(buffer); position += count; read?.Invoke(position);
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Shipping_manifest_is_official_pinned_x64_package()
    {
        using var source = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "webview2-artifact.json"));
        var artifact = WebViewArtifact.Read(source);
        Assert.Equal("msedge.sf.dl.delivery.mp.microsoft.com", artifact.Url.Host);
        Assert.InRange(artifact.Bytes, 50 * 1024 * 1024, 512 * 1024 * 1024);
        Assert.Equal(64, artifact.Sha256.Length);
    }

    [Theory]
    [InlineData("http://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe")]
    [InlineData("https://mirror.example/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe")]
    [InlineData("https://msedge.sf.dl.delivery.mp.microsoft.com.evil.example/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe")]
    [InlineData("https://msedge.sf.dl.delivery.mp.microsoft.com:444/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe")]
    [InlineData("https://user@msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe")]
    [InlineData("https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe?q=1")]
    [InlineData("https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/a/MicrosoftEdgeWebView2RuntimeInstallerX64.exe#fragment")]
    [InlineData("https://go.microsoft.com/fwlink/?linkid=2124701")]
    public void Mutable_or_unofficial_sources_are_rejected(string url)
    {
        var data = System.Text.Json.JsonSerializer.Serialize(new { architecture = "x64", url, bytes = 60 * 1024 * 1024, sha256 = new string('a', 64) });
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(data));
        Assert.Throws<InvalidDataException>(() => WebViewArtifact.Read(source));
    }

    [Theory]
    [InlineData("arm64", 62914560, "a")]
    [InlineData("x64", 0, "a")]
    [InlineData("x64", 536870913, "a")]
    [InlineData("x64", 62914560, "g")]
    public void Unsupported_architecture_or_bad_pin_is_rejected(string architecture, long bytes, string hash)
    {
        var data = System.Text.Json.JsonSerializer.Serialize(new { architecture, url = Artifact.Url.AbsoluteUri, bytes, sha256 = string.Concat(Enumerable.Repeat(hash, 64)) });
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(data));
        Assert.Throws<InvalidDataException>(() => WebViewArtifact.Read(source));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Verified_download_reports_real_bytes_and_retains_locked_file(bool contentLength)
    {
        var updates = new List<SetupProgress>();
        using var handler = new Handler((request, _) =>
        {
            Assert.Equal(Artifact.Url, request.RequestUri);
            HttpContent body = contentLength ? new ByteArrayContent(payload) : new StreamContent(new Body(payload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body });
        });
        using var client = new HttpClient(handler);
        using (var result = await WebViewDownload.FetchAsync(client, Artifact, Destination, updates.Add, default))
        {
            Assert.True(File.Exists(Destination));
            Assert.Equal(Artifact.Bytes, result.Length);
            result.Position = 0;
            Assert.Equal(Artifact.Sha256, Convert.ToHexString(await SHA256.HashDataAsync(result)).ToLowerInvariant());
            Assert.Throws<IOException>(() => File.Open(Destination, FileMode.Open, FileAccess.Write, FileShare.None));
        }
        Assert.Equal(payload, File.ReadAllBytes(Destination)); Assert.Equal(1, handler.Calls);
        var download = updates.Where(x => x.CanCancel).ToArray();
        Assert.Equal(0, download[0].Received); Assert.Equal(Artifact.Bytes, download[^1].Received);
        Assert.Equal(100, download[^1].Percentage);
        Assert.Equal(download.Select(x => x.Received).Order(), download.Select(x => x.Received));
        Assert.False(updates[^1].CanCancel); Assert.Null(updates[^1].Percentage);
    }

    [Theory]
    [InlineData(302)] [InlineData(404)] [InlineData(500)]
    public async Task Redirect_or_http_failure_is_not_retried_or_saved(int status)
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(payload) }));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, default));
        Assert.Equal(12030, error.ExitCode); Assert.Equal(1, handler.Calls); Assert.False(File.Exists(Destination));
    }

    [Theory]
    [InlineData("wrong-header")] [InlineData("short-body")] [InlineData("long-body")]
    [InlineData("modified-same-size")] [InlineData("encoded")] [InlineData("interrupted")]
    public async Task Bad_or_incomplete_package_is_removed_before_execution(string scenario)
    {
        var data = payload.ToArray();
        if (scenario == "modified-same-size") data[100] ^= 1;
        if (scenario == "short-body") data = data[..^1];
        if (scenario == "long-body") data = [.. data, 1];
        using var handler = new Handler((_, _) =>
        {
            var content = new StreamContent(new Body(data, interrupt: scenario == "interrupted"));
            if (scenario == "wrong-header") content.Headers.ContentLength = Artifact.Bytes - 1;
            if (scenario == "encoded") content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, default));
        Assert.Equal(12030, error.ExitCode); Assert.Equal(1, handler.Calls); Assert.False(File.Exists(Destination));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task User_can_cancel_before_or_during_download_without_partial_file(bool before)
    {
        using var cancel = new CancellationTokenSource(); if (before) cancel.Cancel();
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new Body(payload, n => { if (n >= 2048) cancel.Cancel(); })) }));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, cancel.Token));
        Assert.Equal(1602, error.ExitCode); Assert.Equal(before ? 0 : 1, handler.Calls); Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Stalled_body_has_bounded_deadline_and_cleans_up()
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Body(payload, stall: true)) }));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, default, TimeSpan.FromMilliseconds(100)));
        Assert.Equal(12002, error.ExitCode); Assert.Equal(1, handler.Calls); Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Network_failure_is_short_and_does_not_expose_raw_exception()
    {
        using var handler = new Handler((_, _) => throw new HttpRequestException("private fixture details"));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, default));
        Assert.Equal(12029, error.ExitCode); Assert.DoesNotContain("private fixture", error.Message);
        Assert.Equal(1, handler.Calls); Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Existing_file_is_neither_overwritten_nor_removed()
    {
        File.WriteAllText(Destination, "preserve fixture");
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) }));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<SetupFailure>(() => WebViewDownload.FetchAsync(client, Artifact, Destination, _ => { }, default));
        Assert.Equal("preserve fixture", File.ReadAllText(Destination));
    }
}

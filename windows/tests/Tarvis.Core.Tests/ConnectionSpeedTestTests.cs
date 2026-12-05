using System.Net;
using System.Net.Http;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ConnectionSpeedTestTests
{
    private sealed class Endpoint(bool truncated = false, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public long Downloaded, Uploaded;
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            Assert.Equal("https", request.RequestUri!.Scheme); Assert.Equal(ConnectionSpeedTest.Host, request.RequestUri.Host);
            Assert.Equal(HttpVersion.Version11, request.Version);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/__up", request.RequestUri.AbsolutePath);
                long size = request.Content!.Headers.ContentLength!.Value;
                Assert.InRange(size, 16 * 1024, 8 * 1024 * 1024);
                await request.Content.CopyToAsync(Stream.Null, token);
                Interlocked.Add(ref Uploaded, size);
                return new(status) { Content = new ByteArrayContent([]) };
            }
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal("/__down", request.RequestUri.AbsolutePath);
            int length = int.Parse(request.RequestUri.Query[7..]);
            Interlocked.Add(ref Downloaded, length);
            return new(status) { Content = new StreamContent(new GeneratedBody(truncated ? length - 1 : length)) };
        }
    }
    private sealed class GeneratedBody : Stream
    {
        private readonly int length;
        private int remaining;
        public GeneratedBody(int length) { this.length = length; remaining = length; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => length - remaining; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { int n = Math.Min(count, remaining); Array.Clear(buffer, offset, n); remaining -= n; return n; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [Fact]
    public async Task ParallelTestIsTrafficBoundedAndMeasuresBothDirectionsWithoutSavingPayload()
    {
        using var endpoint = new Endpoint();
        int guards = 0;
        var result = await ConnectionSpeedTest.RunAsync(endpoint, null, default, _ => { Interlocked.Increment(ref guards); return Task.CompletedTask; });
        Assert.InRange(endpoint.Downloaded, 1, ConnectionSpeedTest.MaxDirectionBytes);
        Assert.InRange(endpoint.Uploaded, 1, ConnectionSpeedTest.MaxDirectionBytes);
        Assert.True(result.Download.BitsPerSecond > 0); Assert.True(result.Upload.BitsPerSecond > 0);
        Assert.Equal(endpoint.Downloaded - 4 * 64 * 1024, result.Download.Bytes);
        Assert.Equal(endpoint.Uploaded - 4 * 64 * 1024, result.Upload.Bytes);
        Assert.True(guards >= 4);
    }
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    [InlineData(false, HttpStatusCode.Redirect)]
    public async Task TruncatedBlockedOrRedirectedResponsesNeverBecomeSuccessfulSpeed(bool truncated, HttpStatusCode status)
    {
        using var endpoint = new Endpoint(truncated, status);
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectionSpeedTest.RunAsync(endpoint, null, default));
        Assert.Equal(0, endpoint.Uploaded);
    }
    [Fact]
    public async Task CancellationAndChangedConnectionStopWithoutAutomaticRetry()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        using var endpoint = new Endpoint();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConnectionSpeedTest.RunAsync(endpoint, null, cancelled.Token));
        Assert.Equal(0, endpoint.Uploaded);
        await Assert.ThrowsAsync<IOException>(() => ConnectionSpeedTest.RunAsync(endpoint, null, default, _ => throw new IOException("Connection changed")));
        Assert.Equal(0, endpoint.Uploaded);
    }
}

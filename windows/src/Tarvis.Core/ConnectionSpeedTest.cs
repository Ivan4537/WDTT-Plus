using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Tarvis.Core;

public sealed record SpeedTestProgress(string Stage, long Bytes);
public sealed record SpeedTestDirection(decimal BitsPerSecond, long Bytes, long Milliseconds);
public sealed record SpeedTestResult(SpeedTestDirection Download, SpeedTestDirection Upload);

public static class ConnectionSpeedTest
{
    public const string Host = "speed.cloudflare.com";
    public const long MaxDirectionBytes = 256L * 1024 * 1024;
    public const long MaxPayloadBytes = 2 * MaxDirectionBytes;
    private const int ParallelStreams = 4, WarmupSize = 64 * 1024;

    // One user-initiated test: per-stream TLS warm-up, parallel ramp-up, bounded
    // traffic/time/memory. No periodic network requests or automatic retries.
    public static async Task<SpeedTestResult> RunAsync(HttpMessageHandler handler, IProgress<SpeedTestProgress>? progress, CancellationToken token,
        Func<CancellationToken, Task>? ensureCurrent = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(70));
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Tarvis/" + RuntimeContract.Version);
        client.DefaultRequestHeaders.CacheControl = new() { NoCache = true, NoStore = true };
        var down = await MeasureAsync(client, false, progress, deadline.Token, ensureCurrent);
        var up = await MeasureAsync(client, true, progress, deadline.Token, ensureCurrent);
        return new(down, up);
    }

    private static async Task<SpeedTestDirection> MeasureAsync(HttpClient client, bool upload, IProgress<SpeedTestProgress>? progress,
        CancellationToken token, Func<CancellationToken, Task>? ensureCurrent)
    {
        using var failure = CancellationTokenSource.CreateLinkedTokenSource(token);
        token = failure.Token;
        string stage = upload ? "upload" : "download";
        progress?.Report(new(upload ? "warmup_upload" : "warmup_download", 0));
        await Task.WhenAll(Enumerable.Range(0, ParallelStreams).Select(_ => TransferAsync(WarmupSize)));
        if (ensureCurrent != null) await ensureCurrent(token);
        long remaining = MaxDirectionBytes - WarmupSize * ParallelStreams, completed = 0, reportedAt = -250;
        object sync = new();
        var phase = Stopwatch.StartNew();
        progress?.Report(new(stage, 0));
        await Task.WhenAll(Enumerable.Range(0, ParallelStreams).Select(async _ =>
        {
            int nextSize = 64 * 1024;
            while (phase.Elapsed < TimeSpan.FromSeconds(10))
            {
                int size;
                lock (sync) { size = (int)Math.Min(remaining, nextSize); remaining -= size; }
                if (size == 0) break;
                if (ensureCurrent != null) await ensureCurrent(token);
                token.ThrowIfCancellationRequested();
                var clock = Stopwatch.StartNew();
                await TransferAsync(size);
                long elapsed = Math.Max(1, clock.ElapsedMilliseconds);
                lock (sync)
                {
                    completed += size;
                    if (phase.ElapsedMilliseconds - reportedAt >= 250) { reportedAt = phase.ElapsedMilliseconds; progress?.Report(new(stage, completed)); }
                }
                // Aim for about one second per completed request. In-flight
                // uploads must be acknowledged; socket-buffer writes are not speed.
                nextSize = (int)Math.Clamp(size * 1000L / elapsed, 16 * 1024, 8 * 1024 * 1024);
            }
        }));
        token.ThrowIfCancellationRequested();
        long duration = Math.Max(1, phase.ElapsedMilliseconds);
        if (completed == 0) throw new IOException("Speed test sample unavailable");
        progress?.Report(new(stage, completed));
        return new(completed * 8000m / duration, completed, duration);

        async Task TransferAsync(int size)
        {
            try
            {
            using var request = new HttpRequestMessage(upload ? HttpMethod.Post : HttpMethod.Get,
                upload ? $"https://{Host}/__up" : $"https://{Host}/__down?bytes={size}")
            { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            if (upload) request.Content = new TestUpload(size);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Headers.Location != null) throw new HttpRequestException("Speed test service unavailable");
            using var stream = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[64 * 1024];
            long bytes = 0, limit = upload ? 4096 : size;
            while (bytes < limit)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - bytes)), token);
                if (read == 0) break;
                bytes += read;
            }
            if (!upload && (bytes != size || response.Content.Headers.ContentLength is { } length && length != size))
                throw new IOException("Incomplete speed test response");
            }
            catch { failure.Cancel(); throw; }
        }
    }

    private sealed class TestUpload(int size) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = size; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => WriteAsync(stream, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token) => WriteAsync(stream, token);
        private async Task WriteAsync(Stream stream, CancellationToken token)
        {
            byte[] buffer = RandomNumberGenerator.GetBytes(64 * 1024);
            for (int remaining = size; remaining > 0;)
            {
                int count = Math.Min(remaining, buffer.Length);
                await stream.WriteAsync(buffer.AsMemory(0, count), token); remaining -= count;
            }
        }
    }
}

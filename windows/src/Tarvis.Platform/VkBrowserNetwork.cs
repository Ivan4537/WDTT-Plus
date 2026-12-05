using System.Net;
using System.Net.Sockets;
using System.Text;
using Tarvis.Core;

namespace Tarvis.Platform;

// HTTPS CONNECT tunnel only. TLS, cookies and login forms remain inside
// WebView2; the application never intercepts their contents or certificates.
public sealed class VkBrowserNetwork : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim capacity = new(24);
    private readonly HashSet<Task> connections = [];
    private readonly Task accepting;
    public string Proxy => "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
    public VkBrowserNetwork()
    {
        listener.Start(24); accepting = AcceptAsync();
    }
    private async Task AcceptAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(lifetime.Token);
                if (!await capacity.WaitAsync(0, lifetime.Token)) { client.Dispose(); continue; }
                Task task = ServeAsync(client); lock (connections) connections.Add(task);
                _ = task.ContinueWith(done => { lock (connections) connections.Remove(done); capacity.Release(); }, TaskScheduler.Default);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
        {
            limit.CancelAfter(TimeSpan.FromMinutes(8));
            try
            {
                var stream = client.GetStream(); var header = new List<byte>(); byte[] one = new byte[1];
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(15));
                    while (header.Count < 4096)
                    {
                        if (await stream.ReadAsync(one, handshake.Token) == 0) return;
                        header.Add(one[0]);
                        if (header.Count >= 4 && header.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray())) break;
                    }
                }
                string[] first = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n")[0].Split(' ');
                if (header.Count >= 4096 || first.Length != 3 || first[0] != "CONNECT" || first[2] is not ("HTTP/1.1" or "HTTP/1.0") ||
                    !first[1].EndsWith(":443", StringComparison.Ordinal)) return;
                string host = first[1][..^4].ToLowerInvariant();
                if (!Allowed(host)) return;
                var underlay = VkAccountNetwork.Select();
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(limit.Token); connect.CancelAfter(TimeSpan.FromSeconds(12));
                await using var remote = await VkAccountNetwork.ConnectAsync(underlay, host, 443, connect.Token);
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), limit.Token);
                Task up = stream.CopyToAsync(remote, limit.Token), down = remote.CopyToAsync(stream, limit.Token);
                await Task.WhenAny(up, down); limit.Cancel();
                try { await Task.WhenAll(up, down); } catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or VkAccountException) { }
        }
    }
    public static bool Allowed(string host) => host.Length is > 0 and <= 253 &&
        new[] { "vk.ru", "vk.com", "vk.me", "vkuser.net", "vk-cdn.net", "userapi.com", "vkuserphoto.ru", "vkuseraudio.net", "vkuserlive.net", "okcdn.ru" }
            .Any(domain => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal));
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); listener.Stop(); await accepting;
        Task[] pending; lock (connections) pending = connections.ToArray();
        await Task.WhenAll(pending); lifetime.Dispose();
    }
}

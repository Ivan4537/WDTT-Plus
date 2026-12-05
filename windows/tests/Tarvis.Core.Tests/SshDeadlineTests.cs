using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class SshDeadlineTests
{
    [Theory][InlineData(false)][InlineData(true)]
    public async Task HandshakeTimeoutClosesStalledBannerAndKeyExchange(bool banner)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var peer = new SshClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, "fixture", "fixture");
        var connection = Task.Run(() => SshConnection.ConnectAsync(peer, default, TimeSpan.FromSeconds(1)));
        using var accepted = await listener.AcceptTcpClientAsync();
        if (banner) await accepted.GetStream().WriteAsync("SSH-2.0-Fixture\r\n"u8.ToArray());
        await Assert.ThrowsAsync<TimeoutException>(() => connection.WaitAsync(TimeSpan.FromSeconds(5)));
        // Closing the connect attempt closes its TCP socket too.
        var bytes = new byte[8192];
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { while (await accepted.GetStream().ReadAsync(bytes, limit.Token) != 0) { } }
        catch (IOException) { /* A reset is also a closed socket. */ }
    }
    [Fact]
    public async Task CallerCancellationRemainsCancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var peer = new SshClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, "fixture", "fixture");
        using var cancel = new CancellationTokenSource();
        var connection = Task.Run(() => SshConnection.ConnectAsync(peer, cancel.Token));
        using var accepted = await listener.AcceptTcpClientAsync(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}

using System.IO.Pipes;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class PipeLifetimeTests
{
    [Fact]
    public async Task DelayedClientReadsWholeReplyAndServerReusesItsPipe()
    {
        string name = "wdtt-test-" + Guid.NewGuid().ToString("N");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536);
        for (int i = 0; i < 3; i++)
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var accepting = server.WaitForConnectionAsync(deadline.Token);
            await client.ConnectAsync(deadline.Token); await accepting;
            var expected = new RpcResponse(2, Guid.NewGuid(), true, new string('Ж', 1500));
            var replying = PipeProtocol.WriteResponseAsync(server, expected, deadline.Token);
            await Task.Delay(100, deadline.Token);
            Assert.False(replying.IsCompleted);
            Assert.Equal(expected, await PipeProtocol.ReadAsync<RpcResponse>(client, deadline.Token));
            Assert.False(replying.IsCompleted);
            client.Dispose();
            await replying;
            server.Disconnect();
        }
    }

    [Fact]
    public async Task ClientThatKeepsPipeOpenCannotPreventCancellation()
    {
        string name = "wdtt-test-" + Guid.NewGuid().ToString("N");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var accepting = server.WaitForConnectionAsync(deadline.Token);
        await client.ConnectAsync(deadline.Token); await accepting;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var replying = PipeProtocol.WriteResponseAsync(server, new(2, Guid.NewGuid(), true, "ready"), stop.Token);
        await PipeProtocol.ReadAsync<RpcResponse>(client, deadline.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replying);
        server.Disconnect();
    }
}

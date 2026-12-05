using Tarvis.Protocol;

namespace Tarvis.Core;

// Keep an acknowledged start ahead of a later stop, even when the caller
// cancels after sending it. Closing its pipe early cannot cancel server work.
public sealed class ConnectionCommands(Func<RpcRequest, CancellationToken, Task<RpcResponse>> send)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object state = new();
    private bool exiting;
    private long epoch;

    public async Task<RpcResponse> SendAsync(RpcRequest request, CancellationToken token = default)
    {
        if (request.Operation is not ("connect" or "connect_if_idle" or "connect_if_current" or "resume_trusted" or "check_hashes" or "disconnect"))
            throw new ArgumentException("Not a connection command", nameof(request));
        long expected;
        lock (state) expected = epoch;
        await gate.WaitAsync(token);
        try
        {
            lock (state)
                if (request.Operation != "disconnect" && (exiting || epoch != expected)) throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
            // The transport still has its own bounded deadline. Wait for its
            // reply before releasing the gate to a disconnect, not the caller's
            // cancellation. Never resend an ambiguous start.
            var reply = await send(request, CancellationToken.None);
            token.ThrowIfCancellationRequested();
            return reply;
        }
        finally { gate.Release(); }
    }

    public async Task StopForExitAsync(Func<bool> serviceStopped, Func<bool>? serviceBelongsToAnotherUser = null)
    {
        lock (state) { exiting = true; epoch++; }
        await gate.WaitAsync();
        try
        {
            // Drain in-flight commands first. An installation assigned to another
            // Windows account is not owned by this UI and must not be disconnected.
            if (serviceStopped() || serviceBelongsToAnotherUser?.Invoke() == true) return;
            RpcResponse reply;
            try { reply = await send(new() { Operation = "disconnect" }, CancellationToken.None); }
            catch when (serviceStopped()) { return; }
            if (!reply.Ok || reply.Snapshot is not { State: "disconnected" or "other_user_active" })
                throw new IOException("Service did not confirm disconnection");
        }
        finally { gate.Release(); }
    }

    public void CancelExit()
    {
        lock (state) { exiting = false; epoch++; }
    }
}

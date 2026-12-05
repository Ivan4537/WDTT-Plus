using Renci.SshNet;

namespace Tarvis.Admin;

internal static class SshConnection
{
    internal static async Task ConnectAsync(SshClient peer, CancellationToken token, TimeSpan? limit = null)
    {
        token.ThrowIfCancellationRequested();
        peer.ConnectionInfo.Timeout = limit ?? TimeSpan.FromSeconds(30);
        // SSH.NET publishes its Session only after authentication. Disposing
        // the client during ConnectAsync cannot close that in-flight session.
        // Await its bounded handshake instead of abandoning it and overlapping
        // a retry. Never send a command after cancellation, even if login won.
        try { await peer.ConnectAsync(token).ConfigureAwait(false); token.ThrowIfCancellationRequested(); }
        catch (Exception error) when (token.IsCancellationRequested || error is Renci.SshNet.Common.SshOperationTimeoutException)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }
}

using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Tarvis.Admin;

// Only local types/codes and a few exact CLI signatures select our own messages.
// Neither exception messages nor remote stdout/stderr are user-facing diagnostics.
internal static class SshFailures
{
    internal static PrivateKeyFile? ReadKey(Stream stream, bool present, string passphrase)
    {
        if (!present) return null;
        try { return new PrivateKeyFile(stream, passphrase); }
        catch { throw new AdminException("private_key"); }
    }

    internal static string ConnectionCode(Exception error, CancellationToken token)
    {
        if (token.IsCancellationRequested) return "cancelled";
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (current is SshAuthenticationException) return "authentication";
            if (current is SocketException socket) return socket.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "dns",
                SocketError.ConnectionRefused => "connection_refused",
                SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown => "network_unreachable",
                SocketError.TimedOut => "timeout",
                SocketError.ConnectionReset or SocketError.ConnectionAborted => "connection_closed",
                SocketError.AccessDenied => "network_denied",
                _ => "connection"
            };
            if (current is TimeoutException or SshOperationTimeoutException or OperationCanceledException) return "timeout";
            if (current is SshConnectionException { DisconnectReason: DisconnectReason.ConnectionLost }) return "connection_closed";
        }
        return error is SshConnectionException ? "ssh_protocol" : "connection";
    }

    internal static string CommandCode(int? exitStatus, byte[] stderr)
    {
        string text = Encoding.UTF8.GetString(stderr).Trim();
        if (text.StartsWith("sudo:", StringComparison.Ordinal) &&
            (text.Contains("a password is required", StringComparison.Ordinal) || text.Contains("not allowed", StringComparison.Ordinal) ||
             text.Contains("sudoers", StringComparison.Ordinal) || text.Contains("a terminal is required", StringComparison.Ordinal))) return "sudo";
        if (text.Contains("/usr/local/bin/wdtt-server", StringComparison.Ordinal))
        {
            if (exitStatus == 127 && (text.Contains("not found", StringComparison.Ordinal) || text.Contains("No such file or directory", StringComparison.Ordinal))) return "admin_missing";
            if (exitStatus == 126 && text.Contains("Permission denied", StringComparison.Ordinal)) return "command_permission";
        }
        return "command_failed";
    }
}

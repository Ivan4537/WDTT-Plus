using System.Security.Cryptography;
using Renci.SshNet;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public static class SshHostKeyProbe
{
    // No credentials enter this operation. Abort key exchange before authentication;
    // the real transports only accept the subsequently confirmed, persisted pin.
    public static Task<string> ReadAsync(string host, int port, CancellationToken token = default)
    {
        if (!ConnectionLink.ValidHost(host) || port is < 1 or > 65535) throw new ProfileEditException("Проверьте SSH-адрес и порт.");
        return Task.Run(async () =>
        {
            string? fingerprint = null;
            using var method = new NoneAuthenticationMethod("tarvis-host-key-check");
            using var peer = new SshClient(new ConnectionInfo(host, port, "tarvis-host-key-check", method) { Timeout = TimeSpan.FromSeconds(30) });
            peer.HostKeyReceived += (_, args) =>
            {
                fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(args.HostKey)).TrimEnd('=');
                args.CanTrust = false;
            };
            try { await SshConnection.ConnectAsync(peer, token).ConfigureAwait(false); }
            catch when (fingerprint != null && !token.IsCancellationRequested) { return fingerprint; }
            catch (Exception error)
            {
                string code = SshFailures.ConnectionCode(error, token);
                throw new AdminException(code == "connection" ? "host_key_unavailable" : code);
            }
            throw new AdminException("host_key_unavailable");
        }, token);
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;
using Tarvis.Core;

namespace Tarvis.Admin;

public interface IAdminTransport
{
    Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token);
}

public sealed class SshAdminTransport(Action<SshAttempt>? observe = null) : IAdminTransport
{
    public const int MaxResponseBytes = 2 * 1024 * 1024;
    public const string Command = "/usr/local/bin/wdtt-server admin --config-dir /etc/wdtt --request-stdin";
    // The admin "restart" verb only sets restart_required; the Android client also uses systemctl.
    public const string RestartCommand = "systemctl restart wdtt";
    // Encrypted-key decoding in SSH.NET is synchronous; keep it off the UI thread.
    public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token) =>
        Task.Run(() => ExecuteCoreAsync(access, operation, token), token);
    private async Task<byte[]> ExecuteCoreAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
    {
        access.Validate(); token.ThrowIfCancellationRequested();
        operation.ValidateRequestSize(access.MainPassword);
        bool dispatched = false, badHost = false, keyReceived = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string stage = "connect", resultCode = "connection";
        byte[] keyBytes = Encoding.UTF8.GetBytes(access.PrivateKey);
        byte[] request = operation.StoppedRead ? Encoding.UTF8.GetBytes(RestoreScripts.ReadStopped(operation, access.MainPassword)) :
            JsonSerializer.SerializeToUtf8Bytes(new { main_password = access.MainPassword, args = operation.Arguments });
        try
        {
            if (request.Length >= 64 * 1024) throw new ArgumentException();
            using var keyStream = new MemoryStream(keyBytes, writable: false);
            using var key = SshFailures.ReadKey(keyStream, keyBytes.Length > 0, access.Passphrase);
            using AuthenticationMethod method = key == null ? new PasswordAuthenticationMethod(access.User, access.Password) : new PrivateKeyAuthenticationMethod(access.User, key);
            var connection = new ConnectionInfo(access.Host, access.Port, access.User, method) { Timeout = TimeSpan.FromSeconds(30) };
            using var ssh = new SshClient(connection) { KeepAliveInterval = TimeSpan.FromSeconds(10) };
            ssh.ServerIdentificationReceived += (_, _) => stage = "ssh_banner";
            ssh.HostKeyReceived += (_, e) =>
            {
                keyReceived = true;
                stage = "host_key";
                string actual = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
                e.CanTrust = string.Equals(actual, access.HostKey, StringComparison.Ordinal);
                badHost |= !e.CanTrust;
            };
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            await SshConnection.ConnectAsync(ssh, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            deadline.CancelAfter(operation.Timeout);
            bool restart = operation.Name == "restart";
            using var command = ssh.CreateCommand((access.Sudo ? "sudo -n -- " : "") + (operation.StoppedRead ? "bash -s" : restart ? "bash -c " + DeployScripts.Quote(ServerManagementScripts.Restart()) : Command), Encoding.UTF8);
            command.CommandTimeout = operation.Timeout;
            dispatched = true; // conservative: an exec request can reach the peer before an exception
            stage = "command";
            Task execution = command.ExecuteAsync(deadline.Token);
            using var failure = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            // Dispose closes the SSH channel as well as pending reads on cancellation/oversize.
            using var cancel = failure.Token.Register(() => { try { ssh.Dispose(); } catch { } });
            Task<byte[]> stdout = ReadBoundedAsync(command.OutputStream, operation.ResponseLimit, failure);
            Task<byte[]> stderr = ReadBoundedAsync(command.ExtendedOutputStream, 16 * 1024, failure);
            byte[]? output = null, returned = null;
            try
            {
                using (var input = command.CreateInputStream())
                {
                    if (!restart)
                    {
                        await input.WriteAsync(request, failure.Token).ConfigureAwait(false);
                    }
                    // SSH.NET 2026 sends EOF on Dispose only after a non-empty write.
                    // For systemctl send one harmless newline, never the admin credential.
                    await input.WriteAsync(new byte[] { (byte)'\n' }, failure.Token).ConfigureAwait(false);
                }
                await Task.WhenAll(execution, stdout, stderr).ConfigureAwait(false);
                output = await stdout;
                if (restart)
                {
                    if (command.ExitStatus != 0)
                    {
                        using var blocked = JsonDocument.Parse(output);
                        if (blocked.RootElement.TryGetProperty("code", out var code) && code.GetString() == "operation_in_progress")
                            throw new AdminException("operation_in_progress");
                        throw new InvalidDataException();
                    }
                    resultCode = "reply_received"; return "{\"ok\":true}"u8.ToArray();
                }
                // Error JSON is interpreted by AdminClient; no raw stderr escapes this boundary.
                if (command.ExitStatus is null) throw new InvalidDataException();
                if (command.ExitStatus != 0)
                {
                    bool structured = false;
                    try
                    {
                        using var errorDocument = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 24 });
                        structured = errorDocument.RootElement.ValueKind == JsonValueKind.Object &&
                            errorDocument.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False;
                    }
                    catch (JsonException) { }
                    if (!structured) throw new AdminException(operation.Mutating ? "uncertain" : SshFailures.CommandCode(command.ExitStatus, stderr.Result));
                }
                if (output.Length == 0) throw new AdminException(operation.Mutating ? "uncertain" : "empty_response");
                resultCode = "reply_received"; returned = output; return returned;
            }
            finally
            {
                failure.Cancel();
                try { await Task.WhenAll(execution, stdout, stderr).ConfigureAwait(false); } catch { }
                if (stdout.IsCompletedSuccessfully && !ReferenceEquals(stdout.Result, returned)) CryptographicOperations.ZeroMemory(stdout.Result);
                if (stderr.IsCompletedSuccessfully) CryptographicOperations.ZeroMemory(stderr.Result);
            }
        }
        catch (AdminException error) { resultCode = error.Code; throw; }
        catch (Exception error)
        {
            string connectionCode = SshFailures.ConnectionCode(error, token);
            string code = badHost ? "host_key" : dispatched && operation.Mutating ? "uncertain" :
                !dispatched ? connectionCode == "timeout" && keyReceived ? "authentication_timeout" : connectionCode :
                connectionCode == "cancelled" ? connectionCode :
                error is InvalidDataException or JsonException ? "invalid_response" :
                connectionCode == "timeout" ? "command_timeout" : "command_connection";
            resultCode = code; throw new AdminException(code);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes); CryptographicOperations.ZeroMemory(request);
            try { observe?.Invoke(new(stage, clock.ElapsedMilliseconds, resultCode)); } catch { /* Diagnostics cannot repeat or fail a request. */ }
        }
    }
    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationTokenSource failure)
    {
        using var memory = new MemoryStream(); byte[] buffer = new byte[8192];
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer, failure.Token).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + count > limit) throw new InvalidDataException();
                memory.Write(buffer, 0, count);
            }
            return memory.ToArray();
        }
        catch { failure.Cancel(); throw; }
        finally { CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(memory.GetBuffer()); }
    }
}

public sealed class AdminClient(IAdminTransport transport)
{
    public async Task<AdminReply> RunAsync(ServerAccess access, AdminOperation operation, CancellationToken token = default)
    {
        access = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(access))!;
        access.Validate();
        operation.ValidateRequestSize(access.MainPassword);
        if (operation.Arguments.Count >= 3 && operation.Arguments[1] == "--password" && operation.Arguments[2] == access.MainPassword)
            throw new ArgumentException("Owner is not a client");
        byte[] reply;
        try
        {
            try { reply = await transport.ExecuteAsync(access, operation, token).ConfigureAwait(false); }
            catch (AdminException error) when (operation.MayRetryRead && RetryRead(error.Code) && !token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(750), token).ConfigureAwait(false);
                reply = await transport.ExecuteAsync(access, operation, token).ConfigureAwait(false);
            }
        }
        catch (AdminException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { throw new AdminException(operation.Mutating ? "uncertain" : "connection"); }
        try { return AdminReply.Parse(reply, operation, access.MainPassword); }
        catch (AdminException) { throw; }
        catch { throw new AdminException(operation.Mutating ? "uncertain" : "invalid_response"); }
        finally { CryptographicOperations.ZeroMemory(reply); }
    }
    private static bool RetryRead(string code) => code is "connection" or "dns" or "connection_refused" or
        "network_unreachable" or "timeout" or "authentication_timeout" or "connection_closed" or "command_timeout" or "command_connection";
}

using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed class SshDeployTransport : IDeployTransport
{
    public async Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token)
    {
        access.Validate();
        return await Task.Run(async () =>
        {
            byte[] bytes = Encoding.UTF8.GetBytes(access.PrivateKey);
            bool badHost = false;
            SshClient? peer = null;
            try
            {
                using var memory = new MemoryStream(bytes);
                using var key = SshFailures.ReadKey(memory, bytes.Length > 0, access.Passphrase);
                using AuthenticationMethod method = key == null ? new PasswordAuthenticationMethod(access.User, access.Password) : new PrivateKeyAuthenticationMethod(access.User, key);
                peer = new SshClient(new ConnectionInfo(access.Host, access.Port, access.User, method) { Timeout = TimeSpan.FromSeconds(30) }) { KeepAliveInterval = TimeSpan.FromSeconds(10) };
                peer.HostKeyReceived += (_, e) => { e.CanTrust = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=') == access.HostKey; badHost |= !e.CanTrust; };
                await SshConnection.ConnectAsync(peer, token); return (IDeploySession)new Session(peer, access.Sudo);
            }
            catch (AdminException) { peer?.Dispose(); throw; }
            catch (Exception error) { peer?.Dispose(); throw new AdminException(badHost ? "host_key" : SshFailures.ConnectionCode(error, token)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }, token);
    }
    private sealed class Session(SshClient peer, bool sudo) : IDeployProgressSession, IProtectedDeploySession
    {
        private string? protectedAttempt;
        public async Task ArmOperationAsync(string staging, string attempt, CancellationToken token)
        {
            string result = await RunAsync($"{DeployScripts.Quote(staging + "/server-operation")} arm {DeployScripts.Quote(attempt)} {DeployScripts.Quote(staging + "/recovery.sh")}\n", true, token);
            if (result.Trim() != "WDTT_OPERATION_ARMED=" + attempt) throw new AdminException("uncertain");
            protectedAttempt = attempt;
        }
        public async Task FinishOperationAsync(string attempt, CancellationToken token, bool reconciled = false)
        {
            if (reconciled)
            {
                // Caller has independently verified the exact committed install
                // and its archive. A terminal recovery can have finalized it.
                string state = await RunAsync($"{DeployScripts.Quote(DeployOperation.Runtime)} status {DeployScripts.Quote(attempt)}\n", false, token);
                if (state.Trim() is "WDTT_OPERATION_STATUS=recovered" or "WDTT_OPERATION_STATUS=complete")
                { protectedAttempt = null; return; }
            }
            byte[] input = Encoding.UTF8.GetBytes($"{DeployScripts.Quote(DeployOperation.Runtime)} finish {DeployScripts.Quote(attempt)}\n");
            try
            {
                string result = await ExecuteAsync((sudo ? "sudo -n -- " : "") + "bash -s", input, true, token);
                if (result.Trim() != "WDTT_OPERATION_COMPLETE=" + attempt) throw new AdminException("uncertain");
                protectedAttempt = null;
            }
            finally { CryptographicOperations.ZeroMemory(input); }
        }
        public async Task<string> RunAsync(string script, bool mutating, CancellationToken token)
        {
            if (mutating && protectedAttempt is { } attempt) script = DeployOperation.Step(attempt, script);
            byte[] input = Encoding.UTF8.GetBytes(script);
            try { return await ExecuteAsync((sudo ? "sudo -n -- " : "") + "bash -s", input, mutating, token).ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(input); }
        }
        public async Task<string> RunWithProgressAsync(string script, bool mutating, IProgress<DeployProgress> observer, CancellationToken token)
        {
            if (mutating && protectedAttempt is { } attempt) script = DeployOperation.Step(attempt, script);
            byte[] input = Encoding.UTF8.GetBytes(script);
            try { return DeployProgressOutput.Result(await ExecuteAsync((sudo ? "sudo -n -- " : "") + "bash -s", input, mutating, token, observer).ConfigureAwait(false)); }
            finally { CryptographicOperations.ZeroMemory(input); }
        }
        public async Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token)
        {
            bool restore = System.Text.RegularExpressions.Regex.IsMatch(directory, @"\A/var/tmp/wdtt-plus-restore-[0-9a-f]{32}\z") && files.Count == 1 && files.ContainsKey("payload.json");
            bool deploy = System.Text.RegularExpressions.Regex.IsMatch(directory, @"\A/var/tmp/wdtt-plus-deploy-[0-9a-f]{32}\z") && !files.Keys.Any(x => x is not ("server" or "install.sh" or "database.json" or "bot-settings.json" or "server-operation" or "recovery.sh"));
            if (!restore && !deploy) throw new ArgumentException();
            await RunAsync($"set -e\numask 077\nmkdir -m 700 -- {DeployScripts.Quote(directory)}\n", true, token);
            foreach (var file in files)
            {
                if (file.Value.Length is < 1 or > 64 * 1024 * 1024) throw new InvalidDataException();
                string command = (sudo ? "sudo -n -- " : "") + "bash -c " + DeployScripts.Quote($"set -eC; umask 077; [ ! -L {DeployScripts.Quote(directory)} ] && [ \"$(stat -c %u {DeployScripts.Quote(directory)})\" = \"$(id -u)\" ]; cat > {DeployScripts.Quote(directory + "/" + file.Key)}; chmod {(file.Key == "server-operation" ? "700" : "600")} {DeployScripts.Quote(directory + "/" + file.Key)}");
                await ExecuteAsync(command, file.Value, true, token);
            }
        }
        private async Task<string> ExecuteAsync(string commandText, byte[] input, bool mutating, CancellationToken token, IProgress<DeployProgress>? observer = null)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(5));
            using var command = peer.CreateCommand(commandText, Encoding.UTF8); command.CommandTimeout = TimeSpan.FromMinutes(5);
            bool dispatched = false;
            using var cancel = deadline.Token.Register(() => { try { peer.Dispose(); } catch { } });
            Task? execution = null; Task<byte[]>? output = null, error = null;
            try
            {
                dispatched = true; execution = command.ExecuteAsync(deadline.Token);
                output = ReadBounded(command.OutputStream, deadline, observer); error = ReadBounded(command.ExtendedOutputStream, deadline);
                using (var writer = command.CreateInputStream()) { await writer.WriteAsync(input, deadline.Token); }
                await Task.WhenAll(execution, output, error);
                if (command.ExitStatus != 0) throw new AdminException(mutating ? "uncertain" : SshFailures.CommandCode(command.ExitStatus, error.Result));
                return Encoding.UTF8.GetString(output.Result);
            }
            catch (AdminException) { throw; }
            catch (Exception failure)
            {
                bool invalid = failure is InvalidDataException || new[] { output, error }.Any(task =>
                    task?.Exception?.Flatten().InnerExceptions.Any(cause => cause is InvalidDataException) == true);
                string connection = SshFailures.ConnectionCode(failure, token);
                string code = dispatched && mutating ? "uncertain" : connection == "cancelled" ? "cancelled" :
                    invalid ? "invalid_response" : connection == "timeout" ? "command_timeout" : "command_connection";
                throw new AdminException(code);
            }
            finally
            {
                if (execution != null && !execution.IsCompleted) { deadline.Cancel(); try { await execution; } catch { } }
                foreach (var task in new[] { output, error }) if (task != null) { try { CryptographicOperations.ZeroMemory(await task); } catch { } }
            }
        }
        private static async Task<byte[]> ReadBounded(Stream stream, CancellationTokenSource cancel, IProgress<DeployProgress>? observer = null)
        {
            using var memory = new MemoryStream(); byte[] buffer = new byte[4096];
            var progress = observer == null ? null : new DeployProgressOutput(observer);
            try
            {
                int count; while ((count = await stream.ReadAsync(buffer, cancel.Token)) != 0) { if (memory.Length + count > 64 * 1024) throw new InvalidDataException(); memory.Write(buffer, 0, count); progress?.Append(buffer.AsSpan(0, count)); }
                return memory.ToArray();
            }
            catch { cancel.Cancel(); throw; }
            finally { CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(memory.GetBuffer()); }
        }
        public ValueTask DisposeAsync() { peer.Dispose(); return ValueTask.CompletedTask; }
    }
}

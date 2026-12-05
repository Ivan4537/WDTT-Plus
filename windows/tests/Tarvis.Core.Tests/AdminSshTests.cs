using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

// Real SSH transport, synthetic admin peer, temporary keys and loopback only.
// CI installs openssh-server on Linux; Windows reports these cases as skipped.
public sealed class LinuxSshFactAttribute : FactAttribute
{
    public LinuxSshFactAttribute() { if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/sshd")) Skip = "Нужен Linux с OpenSSH server для локального SSH-теста."; }
}
public sealed class LinuxSshTheoryAttribute : TheoryAttribute
{
    public LinuxSshTheoryAttribute() { if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/sshd")) Skip = "Нужен Linux с OpenSSH server для локального SSH-теста."; }
}

public sealed class AdminSshTests
{
    private sealed class Peer : IDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("wdtt-ssh-peer-").FullName;
        private Process? process;
        public ServerAccess Access { get; private set; } = new();
        public string Mode { set => File.WriteAllText(Path.Combine(directory, "mode"), value); }
        public string RequestPath => Path.Combine(directory, "request");
        public string CountPath => Path.Combine(directory, "count");
        public static async Task<Peer> StartAsync(string keyType = "ed25519", string phrase = "")
        {
            var peer = new Peer();
            try { await peer.StartCoreAsync(keyType, phrase); return peer; }
            catch { peer.Dispose(); throw; }
        }
        private async Task StartCoreAsync(string keyType, string phrase)
        {
            string hostKey = Path.Combine(directory, "host"), clientKey = Path.Combine(directory, "client");
            await RunAsync("/usr/bin/ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", hostKey);
            await RunAsync("/usr/bin/ssh-keygen", "-q", "-t", keyType, "-N", phrase, "-f", clientKey);
            string hostPublic = File.ReadAllText(hostKey + ".pub").Split(' ')[1];
            int port;
            using (var listener = new TcpListener(IPAddress.Loopback, 0)) { listener.Start(); port = ((IPEndPoint)listener.LocalEndpoint).Port; }
            Access = new() { Host = "127.0.0.1", Port = port, User = Environment.UserName, PrivateKey = File.ReadAllText(clientKey), Passphrase = phrase,
                MainPassword = "synthetic-owner-value", HostKey = "SHA256:" + Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(hostPublic))).TrimEnd('=') };
            string handler = Path.Combine(directory, "peer.py");
            File.WriteAllText(handler, """
                import json, os, pathlib, sys, time
                root = pathlib.Path(__file__).parent
                command = os.environ.get('SSH_ORIGINAL_COMMAND')
                expected = '/usr/local/bin/wdtt-server admin --config-dir /etc/wdtt --request-stdin'
                if 'wdtt_management_blocked' in command and 'systemctl restart wdtt' in command:
                    assert sys.stdin.buffer.read(65536) == b'\n'
                    with (root / 'count').open('a') as counter: counter.write('1\n')
                    (root / 'request').write_text(command)
                    mode = (root / 'mode').read_text()
                    if mode == 'broken':
                        sys.stderr.write('synthetic-secret-error'); sys.exit(1)
                    sys.exit(0)
                if command == 'bash -s' or command.startswith("bash -c '"):
                    assert (root / 'mode').read_text().startswith('deploy')
                    raw = sys.stdin.buffer.read(64 * 1024 * 1024 + 1)
                    (root / 'handler.pid').write_text(str(os.getpid()))
                    (root / 'request').write_bytes(raw)
                    with (root / 'count').open('a') as counter: counter.write('1\n')
                    mode = (root / 'mode').read_text()
                    if mode == 'deploy-wait': time.sleep(60)
                    if mode == 'deploy-large': print('x' * 100000); sys.exit(0)
                    if mode == 'deploy-broken': print('synthetic-secret-error'); sys.exit(1)
                    if command == 'bash -s': print('WDTT_DEPLOY_TEST=ok')
                    sys.exit(0)
                assert command in (expected, 'sudo -n -- ' + expected)
                raw = sys.stdin.buffer.read(65536)
                request = json.loads(raw)
                assert request['main_password'] == 'synthetic-owner-value'
                (root / 'handler.pid').write_text(str(os.getpid()))
                (root / 'request').write_bytes(raw)
                with (root / 'count').open('a') as counter: counter.write('1\n')
                mode = (root / 'mode').read_text()
                if mode == 'missing':
                    sys.stderr.write('sh: 1: /usr/local/bin/wdtt-server: not found\nsynthetic-secret-error'); sys.exit(127)
                if mode == 'permission':
                    sys.stderr.write('sh: /usr/local/bin/wdtt-server: Permission denied\nsynthetic-secret-error'); sys.exit(126)
                if mode == 'sudo':
                    sys.stderr.write('sudo: a password is required\nsynthetic-secret-error'); sys.exit(1)
                if mode == 'empty': sys.exit(0)
                if mode == 'owner':
                    print(json.dumps(dict(ok=False, message='главный пароль администратора не совпадает'))); sys.exit(1)
                if mode == 'wait': time.sleep(60)
                if mode == 'oversize':
                    sys.stdout.write('x' * (3 * 1024 * 1024)); sys.exit(0)
                if mode == 'large-export':
                    sys.stdout.write('{"ok":true,"padding":"' + 'x' * (3 * 1024 * 1024) + '"}'); sys.exit(0)
                if mode == 'stderr':
                    sys.stderr.write('x' * 32768); sys.exit(1)
                if mode == 'broken':
                    print('synthetic-secret-error'); sys.exit(1)
                if mode == 'false_success':
                    print('{"ok":true}'); sys.exit(1)
                client = dict(password='ABCDEFGHJKLMNPQR', label='Дом', ports='56000,56001,9000', status='active')
                if request['args'][0] == 'create':
                    print(json.dumps(dict(ok=True, password=client)))
                else:
                    print(json.dumps(dict(ok=True, server=dict(wdtt_plus_version='20'), passwords=[client])))
                """);
            Mode = "ok";
            string config = Path.Combine(directory, "sshd_config");
            File.WriteAllText(config, $"""
                Port {port}
                ListenAddress 127.0.0.1
                HostKey {hostKey}
                PidFile {directory}/sshd.pid
                AuthorizedKeysFile {clientKey}.pub
                StrictModes no
                PasswordAuthentication no
                KbdInteractiveAuthentication no
                UsePAM no
                PermitRootLogin yes
                AllowUsers {Environment.UserName}
                ForceCommand /usr/bin/python3 {handler}
                AllowTcpForwarding no
                X11Forwarding no
                PermitTTY no
                LogLevel ERROR
                """);
            var info = new ProcessStartInfo("/usr/sbin/sshd") { UseShellExecute = false, RedirectStandardError = true };
            foreach (string arg in new[] { "-D", "-e", "-f", config }) info.ArgumentList.Add(arg);
            process = Process.Start(info)!;
            for (int n = 0; n < 50; n++)
            {
                if (process.HasExited) throw new InvalidOperationException("Локальный sshd не запустился: " + await process.StandardError.ReadToEndAsync());
                try { using var socket = new TcpClient(); await socket.ConnectAsync(IPAddress.Loopback, port); return; }
                catch (SocketException) { await Task.Delay(50); }
            }
            throw new TimeoutException("Локальный sshd не запустился.");
        }
        private static async Task RunAsync(string executable, params string[] args)
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!; await process.WaitForExitAsync(); Assert.Equal(0, process.ExitCode);
        }
        public void Dispose()
        {
            string pidFile = Path.Combine(directory, "handler.pid");
            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile), out int pid))
            {
                try
                {
                    // Cancellation may orphan the forced command. Kill only this fixture's process.
                    if (File.ReadAllText($"/proc/{pid}/cmdline").Contains(Path.Combine(directory, "peer.py"), StringComparison.Ordinal))
                    { using var handler = Process.GetProcessById(pid); handler.Kill(entireProcessTree: true); handler.WaitForExit(5000); }
                }
                catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException) { }
            }
            if (process != null) { if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } process.Dispose(); }
            Directory.Delete(directory, recursive: true);
        }
    }
    [LinuxSshTheory]
    [InlineData("ed25519", "")]
    [InlineData("ed25519", "fixture-passphrase")]
    [InlineData("rsa", "fixture-passphrase")]
    [InlineData("ecdsa", "fixture-passphrase")]
    public async Task RealSshReadsStdinAndSupportsPinnedHostAndOpenSshKeys(string type, string passphrase)
    {
        using var peer = await Peer.StartAsync(type, passphrase);
        var reply = await new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List());
        Assert.Equal("20", reply.ServerVersion); Assert.Single(reply.Clients);
        using var request = JsonDocument.Parse(File.ReadAllBytes(peer.RequestPath));
        Assert.Equal("synthetic-owner-value", request.RootElement.GetProperty("main_password").GetString());
        Assert.Equal("list", request.RootElement.GetProperty("args")[0].GetString());
        Assert.Single(File.ReadAllLines(peer.CountPath));
    }
    [LinuxSshFact]
    public async Task FirstContactDiscoversTheKeyWithoutCredentialsOrAnAdminCommand()
    {
        using var peer = await Peer.StartAsync();
        string key = await SshHostKeyProbe.ReadAsync(peer.Access.Host, peer.Access.Port);
        Assert.Equal(peer.Access.HostKey, key);
        Assert.False(File.Exists(peer.RequestPath)); Assert.False(File.Exists(peer.CountPath));
        // A later authenticated connection uses exactly the confirmed pin.
        peer.Access.HostKey = key;
        await new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List());
        Assert.Single(File.ReadAllLines(peer.CountPath));
    }
    [LinuxSshFact]
    public async Task AttemptDiagnosticsCannotFailOrRepeatASuccessfulMutation()
    {
        using var peer = await Peer.StartAsync();
        SshAttempt? observed = null;
        var transport = new SshAdminTransport(attempt => { observed = attempt; throw new IOException(); });
        await new AdminClient(transport).RunAsync(peer.Access, AdminOperation.Create("Client", 30));
        Assert.Single(File.ReadAllLines(peer.CountPath));
        Assert.NotNull(observed); Assert.Equal("command", observed.Stage); Assert.Equal("reply_received", observed.Code);
        Assert.DoesNotContain(peer.Access.MainPassword, observed.Summary);
        Assert.DoesNotContain(peer.Access.PrivateKey, observed.ToString());
    }
    [LinuxSshFact]
    public async Task CancellingFirstContactDoesNotCreateAnAdminRequest()
    {
        using var peer = await Peer.StartAsync(); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SshHostKeyProbe.ReadAsync(peer.Access.Host, peer.Access.Port, cancel.Token));
        Assert.False(File.Exists(peer.RequestPath)); Assert.False(File.Exists(peer.CountPath));
    }
    [LinuxSshFact]
    public async Task DiscoveringAChangedKeyDoesNotReplaceTheStoredPin()
    {
        using var peer = await Peer.StartAsync(); peer.Access.HostKey = "SHA256:" + new string('A', 43);
        string actual = await SshHostKeyProbe.ReadAsync(peer.Access.Host, peer.Access.Port);
        Assert.NotEqual(peer.Access.HostKey, actual);
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List()));
        Assert.Equal("host_key", error.Code); Assert.False(File.Exists(peer.RequestPath));
    }
    [LinuxSshFact]
    public async Task IncorrectHostKeyPreventsTheAdminCommand()
    {
        using var peer = await Peer.StartAsync(); peer.Access.HostKey = "SHA256:" + new string('A', 43);
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List()));
        Assert.Equal("host_key", error.Code); Assert.False(File.Exists(peer.RequestPath));
    }
    [LinuxSshFact]
    public async Task AuthenticationFailureIsSeparateAndDoesNotExecute()
    {
        using var peer = await Peer.StartAsync(); peer.Access.PrivateKey = ""; peer.Access.Password = "synthetic-invalid-password";
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List()));
        Assert.Equal("authentication", error.Code); Assert.False(File.Exists(peer.RequestPath));
    }
    [LinuxSshFact]
    public async Task DeploymentAuthenticationFailureDoesNotExecuteOrLeakCredentials()
    {
        using var peer = await Peer.StartAsync(); peer.Access.PrivateKey = ""; peer.Access.Password = "synthetic-invalid-password";
        var error = await Assert.ThrowsAsync<AdminException>(() => new SshDeployTransport().OpenAsync(peer.Access, default));
        Assert.Equal("authentication", error.Code); Assert.False(File.Exists(peer.RequestPath));
        Assert.DoesNotContain(peer.Access.Password, error.ToString());
    }
    [LinuxSshFact]
    public async Task CredentialCheckAuthenticatesWithoutExecutingAnyServerCommand()
    {
        using var peer = await Peer.StartAsync();
        await using var session = await new SshDeployTransport().OpenAsync(peer.Access, default);
        Assert.False(File.Exists(peer.RequestPath)); Assert.False(File.Exists(peer.CountPath));
    }
    [LinuxSshFact]
    public async Task IncorrectKeyPassphraseIsDistinguishedBeforeAuthentication()
    {
        using var peer = await Peer.StartAsync("ed25519", "fixture-passphrase"); peer.Access.Passphrase = "synthetic-wrong-phrase";
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List()));
        Assert.Equal("private_key", error.Code);
        var deployError = await Assert.ThrowsAsync<AdminException>(() => new SshDeployTransport().OpenAsync(peer.Access, default));
        Assert.Equal("private_key", deployError.Code); Assert.False(File.Exists(peer.RequestPath));
        Assert.DoesNotContain(peer.Access.Passphrase, error.ToString()); Assert.DoesNotContain(peer.Access.PrivateKey, deployError.ToString());
    }
    [Fact]
    public async Task RefusedPortIsDistinctForDiscoveryAdministrationAndDeployment()
    {
        // Reserve a loopback TCP port without listening: no external DNS or credentials.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var access = AdminTests.Access(); access.Port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        var probe = await Assert.ThrowsAsync<AdminException>(() => SshHostKeyProbe.ReadAsync(access.Host, access.Port));
        var admin = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(access, AdminOperation.List()));
        var deploy = await Assert.ThrowsAsync<AdminException>(() => new SshDeployTransport().OpenAsync(access, default));
        Assert.All(new[] { probe, admin, deploy }, e => { Assert.Equal("connection_refused", e.Code); Assert.True(e.RequiresAccessReview); });
    }
    [LinuxSshTheory]
    [InlineData("missing", "admin_missing")][InlineData("permission", "command_permission")]
    [InlineData("sudo", "sudo")][InlineData("empty", "empty_response")]
    [InlineData("owner", "main_password")][InlineData("broken", "command_failed")]
    public async Task ReadFailuresIdentifyTheFailedStageWithoutExposingRemoteOutput(string mode, string code)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = mode;
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.List()));
        Assert.Equal(code, error.Code); Assert.Single(File.ReadAllLines(peer.CountPath));
        Assert.DoesNotContain("synthetic-secret", error.ToString()); Assert.DoesNotContain(peer.Access.MainPassword, error.ToString());
    }
    [LinuxSshFact]
    public async Task SudoAndShellMetacharactersDoNotChangeTheFixedCommand()
    {
        using var peer = await Peer.StartAsync(); peer.Access.Sudo = true;
        await new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.Create("';$(false)", 30));
        using var request = JsonDocument.Parse(File.ReadAllBytes(peer.RequestPath));
        Assert.Equal("';$(false)", request.RootElement.GetProperty("args")[2].GetString());
    }
    [LinuxSshTheory]
    [InlineData("oversize")][InlineData("stderr")][InlineData("broken")][InlineData("false_success")]
    [InlineData("missing")][InlineData("permission")][InlineData("sudo")][InlineData("empty")]
    public async Task UnusableMutationResponsesNeverCauseAnotherExecution(string mode)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = mode;
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.Create("Дом", 30)));
        Assert.Equal("uncertain", error.Code); Assert.Single(File.ReadAllLines(peer.CountPath));
        Assert.DoesNotContain("synthetic-secret", error.ToString());
    }
    [LinuxSshTheory]
    [InlineData(false)][InlineData(true)]
    public async Task RestartExecutesTheFixedServiceCommandWithoutSendingCredentials(bool sudo)
    {
        using var peer = await Peer.StartAsync(); peer.Access.Sudo = sudo;
        var reply = await new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.Maintenance("restart"));
        Assert.True(reply.RestartRequested); Assert.Single(File.ReadAllLines(peer.CountPath));
        string command = File.ReadAllText(peer.RequestPath);
        Assert.StartsWith((sudo ? "sudo -n -- " : "") + "bash -c ", command);
        Assert.Contains("wdtt-plus-update.lock", command); Assert.Contains("systemctl restart wdtt", command);
        Assert.DoesNotContain(peer.Access.MainPassword, command);
    }
    [LinuxSshFact]
    public async Task RestartFailureIsUncertainAndIsNotRepeated()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "broken";
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, AdminOperation.Maintenance("restart")));
        Assert.Equal("uncertain", error.Code); Assert.Single(File.ReadAllLines(peer.CountPath)); Assert.DoesNotContain("synthetic-secret", error.ToString());
    }
    [LinuxSshFact]
    public async Task ExportTransportAllowsLargerBoundWithoutRelaxingNormalCommands()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "large-export";
        var transport = new SshAdminTransport();
        byte[] reply = await transport.ExecuteAsync(peer.Access, AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), default);
        Assert.True(reply.Length > SshAdminTransport.MaxResponseBytes);
        CryptographicOperations.ZeroMemory(reply);
        var error = await Assert.ThrowsAsync<AdminException>(() => transport.ExecuteAsync(peer.Access, AdminOperation.List(), default));
        Assert.Equal("invalid_response", error.Code); Assert.Equal(2, File.ReadAllLines(peer.CountPath).Length);
    }
    [LinuxSshTheory]
    [InlineData(false)][InlineData(true)]
    public async Task CancellationClosesSshAndDistinguishesMutationOutcome(bool mutating)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "wait";
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var task = new AdminClient(new SshAdminTransport()).RunAsync(peer.Access, mutating ? AdminOperation.Create("Дом", 30) : AdminOperation.List(), cancel.Token);
        for (int n = 0; n < 100 && !File.Exists(peer.RequestPath); n++) await Task.Delay(30);
        Assert.True(File.Exists(peer.RequestPath)); cancel.Cancel();
        var error = await Assert.ThrowsAsync<AdminException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(mutating ? "uncertain" : "cancelled", error.Code); Assert.Single(File.ReadAllLines(peer.CountPath));
    }
    [LinuxSshFact] public async Task DeployUsesPinnedSshAndStdinForScriptAndBinary()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "deploy";
        await using var session = await new SshDeployTransport().OpenAsync(peer.Access, default);
        const string script = "printf '%s' 'synthetic-private-value'\n";
        Assert.Equal("WDTT_DEPLOY_TEST=ok\n", await session.RunAsync(script, false, default));
        Assert.Equal(script, File.ReadAllText(peer.RequestPath));
        byte[] bytes = new byte[1024 * 1024]; RandomNumberGenerator.Fill(bytes);
        await session.UploadAsync("/var/tmp/wdtt-plus-deploy-" + Guid.NewGuid().ToString("N"), new Dictionary<string, byte[]> { ["server"] = bytes }, default);
        Assert.Equal(bytes, File.ReadAllBytes(peer.RequestPath)); Assert.Equal(3, File.ReadAllLines(peer.CountPath).Length);
    }
    [LinuxSshFact] public async Task StoppedBackupReadUsesProtectedSshStdinAndFullAdminResponseLimit()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "deploy-large";
        var operation = AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id).ForStoppedServer();
        byte[] response = await new SshAdminTransport().ExecuteAsync(peer.Access, operation, default);
        Assert.True(response.Length > 64 * 1024); Assert.True(response.Length < operation.ResponseLimit);
        string script = File.ReadAllText(peer.RequestPath);
        Assert.Contains("hmac.compare_digest", script); Assert.Contains("'--offline'", script);
        Assert.Contains("ActiveState", script); Assert.Single(File.ReadAllLines(peer.CountPath));
        Assert.DoesNotContain(peer.Access.PrivateKey, script);
    }
    [LinuxSshFact] public async Task StoppedReadInvalidResponseDoesNotRetryOrExposeRemoteOutput()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "deploy-broken";
        var error = await Assert.ThrowsAsync<AdminException>(() => new SshAdminTransport().ExecuteAsync(peer.Access, AdminOperation.List().ForStoppedServer(), default));
        Assert.Equal("command_failed", error.Code); Assert.Single(File.ReadAllLines(peer.CountPath));
        Assert.DoesNotContain("synthetic-secret", error.ToString());
    }
    [LinuxSshFact] public async Task DeployWrongHostPinNeverDispatchesScript()
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "deploy"; peer.Access.HostKey = "SHA256:" + new string('A', 43);
        var error = await Assert.ThrowsAsync<AdminException>(() => new SshDeployTransport().OpenAsync(peer.Access, default));
        Assert.Equal("host_key", error.Code); Assert.False(File.Exists(peer.RequestPath));
    }
    [LinuxSshTheory] [InlineData("deploy-broken", "command_failed")][InlineData("deploy-large", "invalid_response")]
    public async Task DeployReadFailureDoesNotClaimSshAuthenticationFailed(string mode, string code)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = mode;
        await using var session = await new SshDeployTransport().OpenAsync(peer.Access, default);
        var error = await Assert.ThrowsAsync<AdminException>(() => session.RunAsync("synthetic-script", false, default));
        Assert.Equal(code, error.Code); Assert.False(error.RequiresAccessReview);
        Assert.Single(File.ReadAllLines(peer.CountPath)); Assert.DoesNotContain("synthetic-secret", error.ToString());
    }
    [LinuxSshTheory] [InlineData(false)][InlineData(true)]
    public async Task DeployCancellationPreservesUncertainMutationWithoutRetry(bool mutating)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = "deploy-wait";
        await using var session = await new SshDeployTransport().OpenAsync(peer.Access, default);
        using var cancel = new CancellationTokenSource();
        var task = session.RunAsync("synthetic-script", mutating, cancel.Token);
        for (int n = 0; n < 100 && !File.Exists(peer.RequestPath); n++) await Task.Delay(30);
        Assert.True(File.Exists(peer.RequestPath)); cancel.Cancel();
        var error = await Assert.ThrowsAsync<AdminException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(mutating ? "uncertain" : "cancelled", error.Code);
        Assert.Single(File.ReadAllLines(peer.CountPath));
    }
    [LinuxSshTheory] [InlineData("deploy-broken")][InlineData("deploy-large")]
    public async Task DeployInvalidMutationReplyIsUncertainAndIsNeverRetried(string mode)
    {
        using var peer = await Peer.StartAsync(); peer.Mode = mode;
        await using var session = await new SshDeployTransport().OpenAsync(peer.Access, default);
        var error = await Assert.ThrowsAsync<AdminException>(() => session.RunAsync("synthetic-script", true, default));
        Assert.Equal("uncertain", error.Code); Assert.Single(File.ReadAllLines(peer.CountPath)); Assert.DoesNotContain("synthetic-secret", error.ToString());
    }
}

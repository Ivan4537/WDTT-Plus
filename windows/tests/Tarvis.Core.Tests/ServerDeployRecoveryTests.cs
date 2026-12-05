using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ServerDeployRecoveryTests
{
    private sealed class Host(string fault = "", bool existing = false, bool active = true, bool enabled = true) : IDeployTransport, IAdminTransport
    {
        public int Applies, Commits, Finalizes, Rollbacks, Cleanups, Uploads, Opens;
        public readonly List<AdminOperation> AdminCalls = [];
        public readonly List<ServerAccess> Accesses = [];
        public Action? DuringUpload;
        public string Phase = "none", Attempt = "", ArchiveAttempt = "";
        private bool installed, changed;
        private string Fault => fault;
        public DeployInspection Before => new(existing ? "app" : "empty", existing ? "19" : "unknown",
            existing ? new string('a', 64) : "none", existing ? new string('b', 64) : "none",
            existing && active, existing && enabled, "none", new string('c', 64));
        public DeployInspection Current => installed ? new("app", DeployContract.ServerVersionText, Bundle.Hash, new string('b', 64),
            !existing || active, !existing || enabled, Phase, new string(changed ? 'e' : 'd', 64)) : Before with { Transaction = Phase };
        public DeployBundle Bundle { get; } = MakeBundle();
        private static DeployBundle MakeBundle()
        {
            byte[] bytes = new byte[64]; return new() { Binary = bytes, Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }
        public Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token)
        {
            Opens++; Accesses.Add(JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(access))!);
            return Task.FromResult<IDeploySession>(new Session(this));
        }
        private sealed class Session(Host host) : IDeploySession
        {
            private bool disconnected;
            public Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token)
            {
                host.Uploads++; host.DuringUpload?.Invoke();
                if (host.Fault == "upload") { disconnected = true; throw new AdminException("uncertain"); }
                return Task.CompletedTask;
            }
            public Task<string> RunAsync(string script, bool mutating, CancellationToken token)
            {
                if (disconnected) throw new AdminException("connection");
                if (script.EndsWith("inspect\n", StringComparison.Ordinal))
                {
                    var p = host.Current;
                    return Task.FromResult($"WDTT_DEPLOY_V1|{p.Owner}|{p.Version}|{p.BinaryHash}|{p.UnitHash}|{(p.Active ? 1 : 0)}|{(p.Enabled ? 1 : 0)}|{p.Transaction}|{p.Fingerprint}\n");
                }
                if (script.Contains("echo WDTT_DEPLOY_APPLY=ok", StringComparison.Ordinal))
                {
                    host.Applies++; host.installed = true; host.Phase = "applying";
                    host.Attempt = script.Split('\n').Single(x => x.StartsWith("ATTEMPT=", StringComparison.Ordinal))[8..].Trim('\'');
                    if (host.Fault is "apply" or "cancel_apply") { disconnected = true; throw host.Fault == "apply" ? new AdminException("uncertain") : new OperationCanceledException(); }
                    return Task.FromResult("WDTT_DEPLOY_APPLY=ok\nWDTT_DEPLOY_UNIT_SHA256=" + new string('b', 64) + "\n");
                }
                if (script.Contains("echo WDTT_DEPLOY_COMMIT=ok", StringComparison.Ordinal))
                {
                    host.Commits++;
                    if (host.Fault == "before_commit") { disconnected = true; throw new AdminException("uncertain"); }
                    host.Phase = "committed";
                    if (host.Fault is "commit" or "commit_changed")
                    { host.changed = host.Fault == "commit_changed"; disconnected = true; throw new AdminException("uncertain"); }
                    return Task.FromResult("WDTT_DEPLOY_COMMIT=ok\n");
                }
                if (script.Contains("echo WDTT_DEPLOY_FINALIZE=ok", StringComparison.Ordinal))
                {
                    host.Finalizes++;
                    if (host.Phase == "none" && host.ArchiveAttempt != host.Attempt) throw new AdminException("uncertain");
                    host.Phase = "none"; host.ArchiveAttempt = host.Attempt;
                    if (host.Finalizes == 1 && host.Fault is "finalize" or "missing_archive" or "wrong_archive")
                    {
                        if (host.Fault == "missing_archive") host.ArchiveAttempt = "";
                        if (host.Fault == "wrong_archive") host.ArchiveAttempt = Guid.NewGuid().ToString("D");
                        disconnected = true; throw new AdminException("uncertain");
                    }
                    return Task.FromResult("WDTT_DEPLOY_FINALIZE=ok\n");
                }
                if (script.Contains("lock\n[ ! -e \"$OWNERSHIP\" ]", StringComparison.Ordinal))
                {
                    host.Rollbacks++;
                    if (host.Phase == "committed") throw new AdminException("uncertain");
                    host.installed = host.Fault == "broken_rollback"; host.Phase = "none";
                    return Task.FromResult("WDTT_DEPLOY_ROLLBACK=ok\n");
                }
                if (script.Contains("rm -rf --", StringComparison.Ordinal)) host.Cleanups++;
                return Task.FromResult("");
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        {
            AdminCalls.Add(operation);
            if (operation.Name == "backup-create") return Task.FromResult(JsonSerializer.SerializeToUtf8Bytes(new { ok = true,
                backup = new { id = AdminMaintenanceTests.Id, created_at = 1700000000, size_bytes = 128, password_count = 1, device_count = 1, valid = fault != "backup" },
                backup_status = new { policy = new { enabled = false, interval_hours = 24, retention_count = 14 }, valid_count = 1, broken_count = 0, total_bytes = 128 } }));
            return Task.FromResult(fault is "health" or "broken_rollback" ? "{\"ok\":false}"u8.ToArray() : AdminTests.Response());
        }
        public ServerDeploy Deploy => new(this, new AdminClient(this));
    }

    [Theory] [InlineData("")] [InlineData("apply")] [InlineData("cancel_apply")] [InlineData("commit")] [InlineData("finalize")]
    public async Task FullReinstallUsesTheSameLostReplyAndRecoveryGuarantees(string fault)
    {
        var host = new Host(fault, existing: true); var access = AdminTests.Access();
        var deploy = host.Deploy; var plan = await deploy.InspectAsync(access);
        Assert.True(plan.MayReinstall);
        if (fault is "apply" or "cancel_apply")
        {
            await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 56000, 56001, 22, "1.1.1.1", reinstall: true));
            Assert.Equal(1, host.Rollbacks);
        }
        else
        {
            var result = await deploy.ApplyAsync(access, plan, host.Bundle, 56000, 56001, 22, "1.1.1.1", reinstall: true);
            Assert.Equal("none", result.Transaction); Assert.Equal(0, host.Rollbacks);
        }
        Assert.Equal(1, host.Applies);
        Assert.Equal("backup-create", host.AdminCalls[0].Name);
    }
    [Theory]
    [InlineData("commit")][InlineData("finalize")]
    public async Task LostCommittedRepliesFinishWithoutRollbackOrRepeatedInstall(string fault)
    {
        var host = new Host(fault); var access = AdminTests.Access(); var deploy = host.Deploy;
        await deploy.ApplyAsync(access, await deploy.InspectAsync(access), host.Bundle, 59980, 59981, 22, "1.1.1.1");
        Assert.Equal(1, host.Applies); Assert.Equal(1, host.Commits); Assert.Equal(0, host.Rollbacks);
        Assert.Equal("none", host.Phase); Assert.Equal(host.Attempt, host.ArchiveAttempt);
        Assert.Equal(1, host.Cleanups); Assert.True(host.Opens >= 4);
    }
    [Theory]
    [InlineData("apply")][InlineData("cancel_apply")][InlineData("before_commit")][InlineData("health")]
    public async Task UncommittedFailureRestoresPreviousStateExactlyOnce(string fault)
    {
        var host = new Host(fault); var access = AdminTests.Access(); var deploy = host.Deploy;
        var plan = await deploy.InspectAsync(access);
        await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal(1, host.Applies); Assert.Equal(1, host.Rollbacks); Assert.Equal(host.Before, host.Current);
        Assert.Equal(1, host.Cleanups);
    }
    [Theory]
    [InlineData("commit_changed")][InlineData("missing_archive")][InlineData("wrong_archive")][InlineData("broken_rollback")]
    public async Task UnprovenRecoveryRemainsUncertain(string fault)
    {
        var host = new Host(fault); var access = AdminTests.Access(); var deploy = host.Deploy; var plan = await deploy.InspectAsync(access);
        var error = await Assert.ThrowsAsync<AdminException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal("uncertain", error.Code); Assert.Equal(1, host.Applies); Assert.Equal(1, host.Cleanups);
        if (fault != "broken_rollback") Assert.Equal(0, host.Rollbacks);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task StoppedUpdateChecksGoDatabaseAndCredentialWithoutStartingService(bool enabled)
    {
        var host = new Host(existing: true, active: false, enabled: enabled); var access = AdminTests.Access(); var deploy = host.Deploy;
        await deploy.ApplyAsync(access, await deploy.InspectAsync(access), host.Bundle, 59980, 59981, 22, "1.1.1.1");
        Assert.False(host.Current.Active); Assert.Equal(enabled, host.Current.Enabled);
        Assert.True(Assert.Single(host.AdminCalls).StoppedRead);
    }
    [Fact]
    public async Task InvalidPersistentBackupStopsBeforeUploadOrMutation()
    {
        var host = new Host("backup", existing: true); var access = AdminTests.Access(); var deploy = host.Deploy;
        var plan = await deploy.InspectAsync(access);
        await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal(0, host.Uploads); Assert.Equal(0, host.Applies); Assert.Equal(0, host.Rollbacks);
    }
    [Theory]
    [InlineData("main")][InlineData("ssh")][InlineData("key")][InlineData("passphrase")][InlineData("sudo")]
    public async Task ChangingAnyAccessCredentialInvalidatesPlanBeforeConnection(string field)
    {
        var host = new Host(); var access = AdminTests.Access(); var deploy = host.Deploy; var plan = await deploy.InspectAsync(access);
        switch (field)
        {
            case "main": access.MainPassword = "different-owner"; break;
            case "ssh": access.Password = "different-ssh"; break;
            case "key": access.Password = ""; access.PrivateKey = "-----BEGIN PRIVATE KEY-----fixture"; break;
            case "passphrase": access.Password = ""; access.PrivateKey = "-----BEGIN PRIVATE KEY-----fixture"; access.Passphrase = "different-passphrase"; break;
            case "sudo": access.Sudo = true; break;
        }
        await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal(1, host.Opens); Assert.Equal(0, host.Uploads);
    }
    [Fact]
    public async Task CallerMutationCannotRedirectPendingOperationOrRecovery()
    {
        var host = new Host("commit"); var access = AdminTests.Access(); var deploy = host.Deploy; var plan = await deploy.InspectAsync(access);
        host.DuringUpload = () => { access.Host = "different.example"; access.HostKey = "SHA256:" + new string('B', 43); access.MainPassword = "different-owner"; };
        await deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1");
        Assert.All(host.Accesses, captured => { Assert.Equal("127.0.0.1", captured.Host); Assert.Equal("owner-test-value", captured.MainPassword); });
    }
    [Fact]
    public async Task InterruptedUploadCleansThroughFreshConnectionWithoutTryingRollback()
    {
        var host = new Host("upload"); var access = AdminTests.Access(); var deploy = host.Deploy; var plan = await deploy.InspectAsync(access);
        await Assert.ThrowsAsync<AdminException>(() => deploy.ApplyAsync(access, plan, host.Bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal(0, host.Applies); Assert.Equal(0, host.Rollbacks); Assert.Equal(1, host.Cleanups);
    }
    [Theory]
    [InlineData("mount", "точке монтирования")][InlineData("python", "Python 3")]
    [InlineData("platform", "x86-64")][InlineData("binary_links", "жёсткие ссылки")]
    public void UnsafePreflightHasReadableRefusal(string reason, string message)
    {
        Assert.Contains(message, Assert.Throws<ProfileEditException>(() => DeployInspection.Parse($"WDTT_DEPLOY_BLOCKED={reason}\n")).Message);
    }
}

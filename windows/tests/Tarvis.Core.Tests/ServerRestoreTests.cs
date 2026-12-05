using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ServerRestoreTests
{
    private static AdminBackupSnapshot Snapshot() => AdminReply.Parse(AdminMaintenanceTests.ExportResponse(AdminMaintenanceTests.Snapshot()),
        AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), "owner").Snapshot!;
    internal sealed class Admin : IAdminTransport
    {
        public List<string> Credentials = []; public List<AdminOperation> Calls = []; public bool FailHealth, Stopped;
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls.Add(operation); Credentials.Add(access.MainPassword);
            if (Stopped && !operation.StoppedRead) throw new AdminException("server_unavailable");
            if (operation.Name == "backup-export") return Task.FromResult(AdminMaintenanceTests.ExportResponse(AdminMaintenanceTests.Snapshot()));
            if (FailHealth && access.MainPassword == "synthetic-owner-value") throw new AdminException("rejected");
            return Task.FromResult(AdminTests.Response());
        }
    }
    internal sealed class Transport : IDeployTransport, IDeploySession
    {
        public int Opens, Uploads, Applies, Rollbacks, Commits, Finalizes;
        public string Phase = "none", Configuration = new('c', 64), Owner = "app", Version = DeployContract.ServerVersionText;
        public bool LostApply, LostCommit, LostFinalize, RecoveryFailure;
        public bool UnsafeMount = false; public string BlockedReason = "";
        public bool Active = true, Enabled = true;
        public string Inspection => $"WDTT_DEPLOY_V1|{Owner}|{Version}|{new string('a', 64)}|{new string('b', 64)}|{(Active ? 1 : 0)}|{(Enabled ? 1 : 0)}|{Phase}|{new string('f', 64)}\nWDTT_RESTORE_V1|{Configuration}\n";
        public Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token) { Opens++; return Task.FromResult<IDeploySession>(this); }
        public Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token)
        { Uploads++; Assert.Matches("^/var/tmp/wdtt-plus-restore-[a-f0-9]{32}$", directory); Assert.Equal("payload.json", Assert.Single(files).Key); return Task.CompletedTask; }
        public Task<string> RunAsync(string script, bool mutating, CancellationToken token)
        {
            if (!mutating && BlockedReason.Length > 0) return Task.FromResult("WDTT_RESTORE_BLOCKED=" + BlockedReason);
            if (script.Contains("echo WDTT_RESTORE_APPLY=ok"))
            { Applies++; Phase = "applying"; Configuration = new('d', 64); if (LostApply) throw new AdminException("uncertain"); return Task.FromResult("WDTT_RESTORE_APPLY=ok\n"); }
            if (script.Contains("echo WDTT_RESTORE_COMMIT=ok"))
            { Commits++; Phase = "committed"; if (LostCommit) throw new AdminException("uncertain"); return Task.FromResult("WDTT_RESTORE_COMMIT=ok\n"); }
            if (script.Contains("echo WDTT_DEPLOY_FINALIZE=ok"))
            { Finalizes++; Phase = "none"; if (LostFinalize) throw new AdminException("uncertain"); return Task.FromResult("WDTT_DEPLOY_FINALIZE=ok\n"); }
            if (script.Contains("if backup_valid; then rollback; else"))
            { Rollbacks++; if (RecoveryFailure) throw new AdminException("uncertain"); Phase = "none"; Configuration = new('c', 64); return Task.FromResult("WDTT_DEPLOY_ROLLBACK=ok\n"); }
            if (script.Contains("WDTT_RESTORE_V1")) return Task.FromResult(UnsafeMount ? "WDTT_RESTORE_BLOCKED=mount\n" : Inspection);
            return Task.FromResult(""); // only staging cleanup
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private static string Encrypted(JsonObject snapshot)
        => AdminReply.Parse(AdminMaintenanceTests.ExportResponse(snapshot), AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), "owner").Snapshot!.Encrypt("vpn.example.org", "fixture-password");
    [Theory] [InlineData("platform", "x86-64")][InlineData("binary_links", "жёсткие ссылки")][InlineData("python", "Python 3")]
    public async Task UnsafeReadOnlyInspectionReportsReasonBeforeAnyMutation(string reason, string message)
    {
        var peer = new Transport { BlockedReason = reason }; var admin = new Admin();
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => new ServerRestore(peer, new(admin)).PrepareAsync(AdminTests.Access(), Snapshot()));
        Assert.Contains(message, error.Message); Assert.Empty(admin.Calls); Assert.Equal(0, peer.Uploads); Assert.Equal(0, peer.Applies);
    }
    [Fact] public void AndroidCompatibleEncryptedFileRetainsValidatedCompleteFiles()
    {
        var imported = AdminBackupSnapshot.ImportEncrypted(Encrypted(AdminMaintenanceTests.Snapshot()), "fixture-password");
        Assert.Equal("vpn.example.org", imported.SourceHost); Assert.Equal(1, imported.ClientCount); Assert.True(imported.HasPolicy); Assert.False(imported.HasOutbound);
        Assert.Equal("synthetic-owner-value", imported.RestoredMainPassword); Assert.DoesNotContain("synthetic", imported.ToString());
        using var json = JsonDocument.Parse(imported.RestorePayload()); Assert.Equal(3, json.RootElement.EnumerateObject().Count());
    }
    [Fact] public void PlainBackupWrongPasswordAndConnectionDocumentsAreNotRestored()
    {
        string encrypted = Encrypted(AdminMaintenanceTests.Snapshot());
        Assert.ThrowsAny<Exception>(() => AdminBackupSnapshot.ImportEncrypted(encrypted, "wrong-password"));
        string plain = TransferDocuments.Decrypt(encrypted, "fixture-password", TransferKind.ServerBackup);
        Assert.ThrowsAny<Exception>(() => AdminBackupSnapshot.ImportEncrypted(plain, "fixture-password"));
        Assert.ThrowsAny<Exception>(() => AdminBackupSnapshot.ImportEncrypted("wdtt://connect?v=1", "fixture-password"));
    }
    [Theory] [InlineData("hash")] [InlineData("count")] [InlineData("partial")]
    [InlineData("version")] [InlineData("future")] [InlineData("source")] [InlineData("duplicate")]
    public void DamagedPortableDocumentsAreRejectedBeforeSsh(string change)
    {
        string document = Encrypted(AdminMaintenanceTests.Snapshot());
        var json = JsonNode.Parse(TransferDocuments.Decrypt(document, "fixture-password", TransferKind.ServerBackup))!.AsObject();
        switch (change)
        {
            case "hash": json["passwords_json_sha256"] = new string('0', 64); break;
            case "count": json["password_count"] = 200; break;
            case "partial": json.Remove("wg_keys_dat_b64"); break;
            case "version": json["version"] = 1; break;
            case "future": json["created_at"] = "2999-01-01T00:00:00Z"; break;
            case "source": json["source_host"] = "host;arbitrary-command"; break;
        }
        string body = json.ToJsonString(); if (change == "duplicate") body = body[..^1] + ",\"password_count\":1}";
        string altered = TransferDocuments.Encrypt(body, "fixture-password", TransferKind.ServerBackup, "fixture");
        Assert.ThrowsAny<Exception>(() => AdminBackupSnapshot.ImportEncrypted(altered, "fixture-password"));
    }
    [Fact] public async Task PreparationHasNoMutationAndSuccessConfirmsNewMainCredential()
    {
        var peer = new Transport(); var admin = new Admin(); var restore = new ServerRestore(peer, new(admin)); var access = AdminTests.Access();
        var plan = await restore.PrepareAsync(access, Snapshot()); Assert.Equal(0, peer.Uploads); Assert.Equal(0, peer.Applies);
        Assert.DoesNotContain(access.Password, plan.Describe()); Assert.DoesNotContain(access.MainPassword, plan.Describe());
        var result = await restore.ApplyAsync(access, plan, plan.Digest);
        Assert.Equal(1, peer.Applies); Assert.Equal(1, peer.Commits); Assert.Equal(1, peer.Finalizes); Assert.Equal(0, peer.Rollbacks);
        Assert.Equal("synthetic-owner-value", result.Access.MainPassword); Assert.NotEqual(result.Access.MainPassword, access.MainPassword);
        Assert.Equal(access.HostKey, result.Access.HostKey); Assert.Contains("synthetic-owner-value", admin.Credentials);
        Assert.DoesNotContain("synthetic-owner", result.ToString());
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task StoppedServerCanPrepareStoredCopyAndRestoreWithoutStartingIt(bool enabled)
    {
        var peer = new Transport { Active = false, Enabled = enabled }; var admin = new Admin { Stopped = true };
        var restore = new ServerRestore(peer, new(admin)); var access = AdminTests.Access();
        var plan = await restore.PrepareStoredAsync(access, AdminMaintenanceTests.Id);
        Assert.Equal(0, peer.Applies); Assert.Equal(0, peer.Uploads);
        var result = await restore.ApplyAsync(access, plan, plan.Digest);
        Assert.Equal("synthetic-owner-value", result.Access.MainPassword); Assert.All(admin.Calls, call => Assert.True(call.StoppedRead));
        Assert.Equal(1, peer.Applies); Assert.Equal(1, peer.Commits); Assert.Equal(1, peer.Finalizes); Assert.Equal(0, peer.Rollbacks);
        Assert.False(peer.Active); Assert.Equal(enabled, peer.Enabled);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task LostStoppedCommitOrFinalizeReplyConfirmsOfflineWithoutRestart(bool commit)
    {
        var peer = new Transport { Active = false, Enabled = false, LostCommit = commit, LostFinalize = !commit };
        var admin = new Admin { Stopped = true }; var restore = new ServerRestore(peer, new(admin)); var access = AdminTests.Access();
        var plan = await restore.PrepareAsync(access, Snapshot()); var result = await restore.ApplyAsync(access, plan, plan.Digest);
        Assert.Equal("synthetic-owner-value", result.Access.MainPassword); Assert.Equal(0, peer.Rollbacks);
        Assert.All(admin.Calls, call => Assert.True(call.StoppedRead)); Assert.False(peer.Active);
    }
    [Theory] [InlineData("backup-create")] [InlineData("backup-delete")] [InlineData("backup-status")]
    [InlineData("restart")] [InlineData("create")] [InlineData("details")]
    public void OfflineReadCannotBeUsedAsMutationOrGeneralSocketFallback(string name)
    {
        AdminOperation operation = name switch
        {
            "backup-create" => AdminOperation.CreateBackup(),
            "backup-delete" => AdminOperation.StoredBackup(name, AdminMaintenanceTests.Id),
            "backup-status" => AdminOperation.Backups(),
            "restart" => AdminOperation.Maintenance(name),
            "create" => AdminOperation.Create("fixture", 0),
            _ => AdminOperation.Client(name, "client-fixture")
        };
        Assert.Throws<ArgumentException>(() => operation.ForStoppedServer());
        Assert.False(AdminOperation.List().StoppedRead);
    }
    [Theory] [InlineData("digest")] [InlineData("host")] [InlineData("credential")]
    public async Task WrongConfirmationOrTargetCannotDispatch(string change)
    {
        var peer = new Transport(); var restore = new ServerRestore(peer, new(new Admin())); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        int opens = peer.Opens; string digest = plan.Digest;
        if (change == "digest") digest = new('0', 64);
        if (change == "host") access.Host = "other.example.org";
        if (change == "credential") access.MainPassword = "other-owner-value";
        await Assert.ThrowsAsync<ProfileEditException>(() => restore.ApplyAsync(access, plan, digest));
        Assert.Equal(opens, peer.Opens); Assert.Equal(0, peer.Uploads); Assert.Equal(0, peer.Applies);
    }
    [Fact] public async Task ChangedConfigCannotUploadOrApplyStalePlan()
    {
        var peer = new Transport(); var restore = new ServerRestore(peer, new(new Admin())); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        peer.Configuration = new('e', 64);
        await Assert.ThrowsAsync<ProfileEditException>(() => restore.ApplyAsync(access, plan, plan.Digest)); Assert.Equal(0, peer.Uploads); Assert.Equal(0, peer.Applies);
    }
    [Theory] [InlineData("standalone", "current", "none")] [InlineData("unknown", "current", "none")]
    [InlineData("app", "19", "none")] [InlineData("app", "current", "applying")] [InlineData("app", "current", "invalid")]
    public async Task UnsupportedOwnerVersionOrPendingTransactionCannotPrepare(string owner, string version, string phase)
    {
        var peer = new Transport { Owner = owner, Version = version == "current" ? DeployContract.ServerVersionText : version, Phase = phase }; var restore = new ServerRestore(peer, new(new Admin()));
        await Assert.ThrowsAsync<ProfileEditException>(() => restore.PrepareAsync(AdminTests.Access(), Snapshot())); Assert.Equal(0, peer.Applies);
    }
    [Fact] public async Task FailedNewCredentialHealthRollsBackOnceWithoutRepeatingRestore()
    {
        var peer = new Transport(); var admin = new Admin(); var restore = new ServerRestore(peer, new(admin)); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        admin.FailHealth = true;
        await Assert.ThrowsAsync<ProfileEditException>(() => restore.ApplyAsync(access, plan, plan.Digest));
        Assert.Equal(1, peer.Applies); Assert.Equal(1, peer.Rollbacks); Assert.Equal(0, peer.Commits);
    }
    [Fact] public async Task MountedConfigurationProducesSpecificRefusalBeforeMutation()
    {
        var peer = new Transport { UnsafeMount = true }; var restore = new ServerRestore(peer, new(new Admin()));
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => restore.PrepareAsync(AdminTests.Access(), Snapshot()));
        Assert.Contains("монтирования", error.Message); Assert.Equal(0, peer.Uploads); Assert.Equal(0, peer.Applies);
    }
    [Fact] public async Task LostApplyAcknowledgementRollsBackWithoutRetryingMutation()
    {
        var peer = new Transport { LostApply = true }; var restore = new ServerRestore(peer, new(new Admin())); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        await Assert.ThrowsAsync<ProfileEditException>(() => restore.ApplyAsync(access, plan, plan.Digest)); Assert.Equal(1, peer.Applies); Assert.Equal(1, peer.Rollbacks);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task LostCommitOrFinalizeReplyNeverRollsBackConfirmedData(bool commit)
    {
        var peer = new Transport { LostCommit = commit, LostFinalize = !commit }; var restore = new ServerRestore(peer, new(new Admin())); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        var result = await restore.ApplyAsync(access, plan, plan.Digest); Assert.Equal("synthetic-owner-value", result.Access.MainPassword);
        Assert.Equal(1, peer.Applies); Assert.Equal(1, peer.Commits); Assert.Equal(1, peer.Finalizes); Assert.Equal(0, peer.Rollbacks);
    }
    [Fact] public async Task UnverifiableRecoveryReturnsUncertainInsteadOfClaimingRollback()
    {
        var peer = new Transport { LostApply = true, RecoveryFailure = true }; var restore = new ServerRestore(peer, new(new Admin())); var access = AdminTests.Access(); var plan = await restore.PrepareAsync(access, Snapshot());
        var error = await Assert.ThrowsAsync<AdminException>(() => restore.ApplyAsync(access, plan, plan.Digest)); Assert.Equal("uncertain", error.Code); Assert.Equal(1, peer.Applies);
    }
    private sealed class Vault : IProfileVault
    {
        public ProfileStore Store = new(); public bool FailSave;
        public ProfileStore Load() => ProfileEdits.Clone(Store);
        public void Save(ProfileStore value) { if (FailSave) throw new IOException("fixture"); Store = ProfileEdits.Clone(value); }
    }
    [Fact] public void SavingNewMainPasswordPreservesOtherProfilesAndLocalConnection()
    {
        var previous = AdminTests.Access(); var next = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(previous))!; next.MainPassword = "restored-owner-value";
        var vault = new Vault(); vault.Store.Profiles[0].Server = previous; vault.Store.Profiles[1].Name = "Other local profile";
        ServerRestore.SaveAccess(vault, 0, previous, new() { Access = next });
        Assert.Equal("restored-owner-value", vault.Store.Profiles[0].Server!.MainPassword); Assert.Equal("Other local profile", vault.Store.Profiles[1].Name);
    }
    [Fact] public void ConcurrentLocalSshChangeAndWriteFailureDoNotClobberProfiles()
    {
        var previous = AdminTests.Access(); var vault = new Vault(); vault.Store.Profiles[0].Server = AdminTests.Access(); vault.Store.Profiles[0].Server!.Host = "changed.example.org";
        Assert.Throws<ProfileEditException>(() => ServerRestore.SaveAccess(vault, 0, previous, new() { Access = previous })); Assert.Equal("changed.example.org", vault.Store.Profiles[0].Server!.Host);
        vault.Store.Profiles[0].Server = previous; vault.FailSave = true;
        Assert.Throws<ProfileEditException>(() => ServerRestore.SaveAccess(vault, 0, previous, new() { Access = previous }));
    }
}

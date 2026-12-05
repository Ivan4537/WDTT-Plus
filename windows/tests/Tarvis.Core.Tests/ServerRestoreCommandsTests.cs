using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ServerRestoreCommandsTests
{
    private sealed class Vault : IProfileVault
    {
        public int Reads, Writes; public ProfileStore Store = new();
        public ProfileStore Load() { Reads++; return ProfileEdits.Clone(Store); }
        public void Save(ProfileStore store) { Writes++; Store = ProfileEdits.Clone(store); }
    }
    private static async Task<(int Code, string Output)> Run(Vault vault, ServerRestoreTests.Transport peer, string[] args, string input = "")
    {
        using var output = new StringWriter(); using var errors = new StringWriter();
        int code = await new AdminCommands(vault, new(new ServerRestoreTests.Admin()), new StringReader(input), output, errors, peer).RunAsync(args);
        return (code, output + errors.ToString());
    }
    [Theory]
    [InlineData("backup-restore", "20261006T120000Z-abcdef123456")]
    [InlineData("backup-restore", "20261006T120000Z-abcdef123456", "--expected", "invalid", "--confirm")]
    [InlineData("backup-restore-preview", "../../passwords.json")]
    [InlineData("backup-file-restore", "file.wdtt", "--confirm")]
    [InlineData("backup-file-preview", "file.wdtt")]
    public async Task InvalidArgumentsRefuseBeforeVaultAndNetwork(params string[] command)
    {
        var vault = new Vault(); var peer = new ServerRestoreTests.Transport();
        Assert.Equal(2, (await Run(vault, peer, ["server", "1", ..command])).Code); Assert.Equal(0, vault.Reads); Assert.Equal(0, peer.Opens);
    }
    [Fact] public async Task PreviewProducesSafeBoundPlanAndExplicitApplyUpdatesOnlySshCredential()
    {
        var vault = new Vault(); vault.Store.Profiles[0].Server = AdminTests.Access(); vault.Store.Profiles[1].Name = "other-profile";
        var peer = new ServerRestoreTests.Transport();
        var preview = await Run(vault, peer, ["server", "1", "backup-restore-preview", AdminMaintenanceTests.Id]);
        Assert.Equal(0, preview.Code); Assert.Equal(0, peer.Applies); Assert.Equal(0, vault.Writes);
        string digest = Regex.Match(preview.Output, "Отпечаток плана: ([0-9a-f]{64})").Groups[1].Value; Assert.Equal(64, digest.Length);
        Assert.DoesNotContain(vault.Store.Profiles[0].Server!.MainPassword, preview.Output);
        var result = await Run(vault, peer, ["server", "1", "backup-restore", AdminMaintenanceTests.Id, "--expected", digest, "--confirm"]);
        Assert.Equal(0, result.Code); Assert.Equal(1, peer.Applies); Assert.Equal(1, vault.Writes);
        Assert.Equal("synthetic-owner-value", vault.Store.Profiles[0].Server!.MainPassword); Assert.Equal("other-profile", vault.Store.Profiles[1].Name);
        Assert.DoesNotContain("synthetic-owner-value", result.Output);
    }
    [Fact] public async Task ChangedServerRejectsPreviouslyReviewedCliDigest()
    {
        var vault = new Vault(); vault.Store.Profiles[0].Server = AdminTests.Access(); var peer = new ServerRestoreTests.Transport();
        var preview = await Run(vault, peer, ["server", "1", "backup-restore-preview", AdminMaintenanceTests.Id]);
        string digest = Regex.Match(preview.Output, "Отпечаток плана: ([0-9a-f]{64})").Groups[1].Value;
        peer.Configuration = new('e', 64);
        Assert.Equal(2, (await Run(vault, peer, ["server", "1", "backup-restore", AdminMaintenanceTests.Id, "--expected", digest, "--confirm"])).Code);
        Assert.Equal(0, peer.Applies); Assert.Equal(0, vault.Writes);
    }
    [Fact] public async Task EncryptedFileWrongPasswordNeverLoadsVaultOrConnects()
    {
        string file = Path.Combine(Path.GetTempPath(), "wdtt-restore-cli-" + Guid.NewGuid().ToString("N") + ".wdtt");
        var snapshot = AdminReply.Parse(AdminMaintenanceTests.ExportResponse(AdminMaintenanceTests.Snapshot()), AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), "owner").Snapshot!;
        File.WriteAllText(file, snapshot.Encrypt("vpn.example.org", "fixture-password"));
        try
        {
            var vault = new Vault(); var peer = new ServerRestoreTests.Transport();
            Assert.NotEqual(0, (await Run(vault, peer, ["server", "1", "backup-file-preview", file, "--password-stdin"], "wrong-password\n")).Code);
            Assert.Equal(0, vault.Reads); Assert.Equal(0, peer.Opens);
        }
        finally { File.Delete(file); }
    }
}

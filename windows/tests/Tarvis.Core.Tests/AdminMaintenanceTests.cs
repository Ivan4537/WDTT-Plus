using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class AdminMaintenanceTests : IDisposable
{
    internal const string Id = "20261006T120000Z-012345abcdef";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wdtt-maintenance-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(x => (byte)(x ^ 0x9a)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private ProfileRepository Vault => new(directory, new Protection());
    private sealed class Transport : IAdminTransport
    {
        public readonly List<AdminOperation> Calls = [];
        public byte[] Reply = "{\"ok\":true}"u8.ToArray();
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        { Calls.Add(operation); return Task.FromResult(Reply.ToArray()); }
    }
    private async Task<(int Code, string Output)> Run(Transport transport, string[] arguments, string stdin = "")
    {
        var output = new StringWriter(); var errors = new StringWriter();
        int code = await new AdminCommands(Vault, new AdminClient(transport), new StringReader(stdin), output, errors).RunAsync(arguments);
        return (code, output.ToString() + errors);
    }
    private void Populate() { var store = Vault.Load(); store.Profiles[0].Server = AdminTests.Access(); Vault.Save(store); }
    internal static JsonObject Snapshot(int padding = 0)
    {
        string db = JsonSerializer.Serialize(new { main_password = "synthetic-owner-value", passwords = new Dictionary<string, object> {
            [AdminTests.ClientPassword] = new { label = "Дом", device_id = "device-a", bind_history = new[] { new { device_id = "device-b", status = "unbound", bound_at = 1 } } } },
            devices = new Dictionary<string, object> { ["device-a"] = new { device_id = "device-a" } }, padding = new string('x', padding) });
        var files = new JsonArray();
        foreach (var (path, text) in new[] { ("passwords.json", db), ("wg-keys.dat", string.Concat(Enumerable.Repeat(Convert.ToBase64String(new byte[32]) + "\n", 4))),
            ("backup-policy.json", "{\"enabled\":false,\"interval_hours\":24,\"retention_count\":14}") })
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            files.Add(new JsonObject { ["path"] = path, ["mode"] = 384, ["size"] = data.Length,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), ["data_b64"] = Convert.ToBase64String(data) });
        }
        return new() { ["format"] = "wdtt-server-snapshot", ["version"] = 3, ["id"] = Id, ["created_at"] = 1700000000,
            ["reason"] = "manual", ["server_version"] = "20", ["password_count"] = 1, ["device_count"] = 0, ["files"] = files };
    }
    internal static byte[] ExportResponse(JsonObject snapshot) => Encoding.UTF8.GetBytes(new JsonObject { ["ok"] = true, ["backup_document"] = snapshot }.ToJsonString());
    private static AdminBackupSnapshot Parse(JsonObject snapshot) => AdminReply.Parse(ExportResponse(snapshot), AdminOperation.StoredBackup("backup-export", Id), "owner").Snapshot!;
    [Fact]
    public void BuildersMatchTheCorpusExecutedByTheGoServer()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "admin-v1.json")));
        foreach (var step in corpus.RootElement.GetProperty("maintenance_steps").EnumerateArray())
        {
            string[] args = step.GetProperty("args").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var operation = args[0] switch
            {
                "update-settings" => AdminOperation.Settings("1.1.1.1,8.8.8.8", 25, "57000,57001,9001", "vpn.example.org"),
                "backup-configure" => AdminOperation.ConfigureBackups(false, 12, 3),
                "backup-create" => AdminOperation.CreateBackup(), "backup-status" => AdminOperation.Backups(),
                "backup-verify" or "backup-export" or "backup-delete" => AdminOperation.StoredBackup(args[0], Id),
                _ => AdminOperation.Maintenance(args[0])
            };
            Assert.Equal(args, operation.Arguments);
        }
    }
    [Theory]
    [InlineData("reset-traffic")][InlineData("restart")][InlineData("cleanup-expired")][InlineData("cleanup-orphans")]
    [InlineData("backup-create")][InlineData("refresh-public-ip")]
    public async Task MutationsRequireConfirmationBeforeVaultOrNetwork(string action)
    {
        var transport = new Transport(); var result = await Run(transport, ["server", "1", action]);
        Assert.Equal(2, result.Code); Assert.Empty(transport.Calls); Assert.False(Directory.Exists(directory));
    }
    [Theory]
    [InlineData("backup-configure", "on", "5", "3", "--confirm")]
    [InlineData("backup-configure", "off", "24", "91", "--confirm")]
    [InlineData("backup-delete", "../../passwd", "--confirm")]
    [InlineData("backup-verify", "arbitrary-shell")]
    [InlineData("settings-set", "https://dns", "50", "1,2,3", "auto", "--confirm")]
    [InlineData("settings-set", "1.1.1.1", "0", "1,2,3", "auto", "--confirm")]
    [InlineData("settings-set", "1.1.1.1", "25", "1,2,3", "host;false", "--confirm")]
    public async Task InvalidMaintenanceNeverConnects(params string[] args)
    {
        var transport = new Transport(); Assert.Equal(2, (await Run(transport, ["server", "1", ..args])).Code);
        Assert.Empty(transport.Calls); Assert.False(Directory.Exists(directory));
    }
    [Theory]
    [InlineData("reset-traffic")][InlineData("restart")][InlineData("cleanup-expired")][InlineData("cleanup-orphans")]
    public async Task LostMutationReplyIsUncertainAndNeverRetried(string action)
    {
        Populate(); var transport = new Transport { Reply = "secret-invalid-json"u8.ToArray() };
        var result = await Run(transport, ["server", "1", action, "--confirm"]);
        Assert.Equal(4, result.Code); Assert.Single(transport.Calls); Assert.DoesNotContain("secret-invalid", result.Output);
    }
    [Theory]
    [InlineData("identity")][InlineData("path")][InlineData("duplicate")][InlineData("missing-policy")]
    [InlineData("hash")][InlineData("size")][InlineData("mode")][InlineData("version")][InlineData("count")][InlineData("future")]
    public void RejectsMalformedOrForeignSnapshots(string change)
    {
        var snapshot = Snapshot(); var files = snapshot["files"]!.AsArray();
        switch (change)
        {
            case "identity": snapshot["id"] = "20261006T120000Z-ffffffffffff"; break;
            case "path": files[0]!["path"] = "../../passwords.json"; break;
            case "duplicate": files.Add(files[0]!.DeepClone()); break;
            case "missing-policy": files.RemoveAt(2); break;
            case "hash": files[0]!["sha256"] = new string('0', 64); break;
            case "size": files[0]!["size"] = 1; break;
            case "mode": files[0]!["mode"] = 511; break;
            case "version": snapshot["version"] = 4; break;
            case "count": snapshot["password_count"] = 2; break;
            case "future": snapshot["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1000; break;
        }
        Assert.ThrowsAny<Exception>(() => Parse(snapshot));
    }
    [Fact]
    public void EncryptionProducesAndroidVersionFourWithVerifiedFilesAndHistoryCount()
    {
        var snapshot = Parse(Snapshot()); string encrypted = snapshot.Encrypt("vpn.example.org", "fixture-password");
        Assert.Equal(TransferKind.ServerBackup, TransferDocuments.Identify(encrypted));
        Assert.DoesNotContain("synthetic-owner", encrypted); Assert.DoesNotContain(AdminTests.ClientPassword, encrypted);
        string plain = TransferDocuments.Decrypt(encrypted, "fixture-password", TransferKind.ServerBackup);
        using var doc = JsonDocument.Parse(plain); var root = doc.RootElement;
        Assert.Equal("wdtt-server-backup", root.GetProperty("format").GetString()); Assert.Equal(4, root.GetProperty("version").GetInt32());
        Assert.Equal(2, root.GetProperty("device_count").GetInt32()); Assert.Equal("server", root.GetProperty("owner_profile_source").GetString());
        foreach (string prefix in new[] { "passwords_json", "wg_keys_dat", "backup_policy_json" })
        {
            byte[] data = Convert.FromBase64String(root.GetProperty(prefix + "_b64").GetString()!);
            Assert.Equal(root.GetProperty(prefix + "_sha256").GetString(), Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        }
        Assert.DoesNotContain("synthetic-owner", snapshot.ToString());
        Assert.ThrowsAny<Exception>(() => TransferDocuments.Decrypt(encrypted, "wrong-password", TransferKind.ServerBackup));
    }
    [Fact]
    public void CurrentExporterRetainsTheGoldenPayloadParsedByAndroid()
    {
        var corpus = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "transfers-v1.json")))!;
        var fixture = corpus["storedBackupWindows"]!;
        var snapshot = Parse(fixture["snapshot"]!.DeepClone().AsObject());
        string password = fixture["password"]!.GetValue<string>();
        string encrypted = snapshot.Encrypt("vpn.example.org", password);
        Assert.Equal(fixture["plaintext"]!.GetValue<string>(), TransferDocuments.Decrypt(encrypted, password, TransferKind.ServerBackup));
    }
    [Fact]
    public void LargeExportHasItsOwnBoundAndOrdinaryRepliesRemainBounded()
    {
        byte[] bytes = ExportResponse(Snapshot(1_700_000));
        Assert.True(bytes.Length > SshAdminTransport.MaxResponseBytes);
        Assert.NotNull(AdminReply.Parse(bytes, AdminOperation.StoredBackup("backup-export", Id), "owner").Snapshot);
        Assert.Throws<InvalidDataException>(() => AdminReply.Parse(bytes, AdminOperation.List(), "owner"));
        Assert.Throws<InvalidDataException>(() => Parse(Snapshot(5_000_001)));
    }
    [Fact]
    public async Task CliExportEncryptsAtomicallyAndRefusesOverwriteBeforeConnecting()
    {
        Populate(); var transport = new Transport { Reply = ExportResponse(Snapshot()) }; string path = Path.Combine(directory, "backup.wdtt");
        string[] args = ["server", "1", "backup-export", Id, path, "--password-stdin"];
        Assert.Equal(2, (await Run(transport, args, "short\n")).Code); Assert.Empty(transport.Calls);
        var result = await Run(transport, args, "fixture-password\n");
        Assert.Equal(0, result.Code); Assert.Single(transport.Calls); Assert.DoesNotContain("fixture-password", result.Output);
        Assert.Equal(TransferKind.ServerBackup, TransferDocuments.Identify(File.ReadAllText(path)));
        byte[] before = File.ReadAllBytes(path); transport.Calls.Clear();
        Assert.Equal(1, (await Run(transport, args, "fixture-password\n")).Code); Assert.Empty(transport.Calls);
        Assert.Equal(before, File.ReadAllBytes(path)); Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}

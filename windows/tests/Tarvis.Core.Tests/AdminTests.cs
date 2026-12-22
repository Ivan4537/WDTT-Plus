using System.Text;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class AdminTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wdtt-admin-tests-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(x => (byte)(x ^ 0x9a)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private ProfileRepository Vault => new(directory, new Protection());
    internal static ServerAccess Access() => new() { Host = "127.0.0.1", User = "user", Password = "ssh-test-value", MainPassword = "owner-test-value", HostKey = "SHA256:" + new string('A', 43) };
    internal const string ClientPassword = "ABCDEFGHJKLMNPQR";
    internal static object Client(string label = "Дом", string password = ClientPassword) => new { password, label, vk_hash = "fixture_hash", ports = "56000,56001,9000", status = "active", expires_at = 0, down_bytes = 123, up_bytes = 45, device_id = "test-device" };
    internal static byte[] Response(params object[] clients) => JsonSerializer.SerializeToUtf8Bytes(new { ok = true, server = new { wdtt_plus_version = DeployContract.ServerVersionText, public_ip = "203.0.113.17" }, passwords = clients });
    private sealed class Transport : IAdminTransport
    {
        public readonly List<AdminOperation> Calls = [];
        public Func<AdminOperation, byte[]> Reply = _ => Response(Client());
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        { Calls.Add(operation); return Task.FromResult(Reply(operation)); }
    }
    private async Task<(int Code, string Text)> Run(Transport transport, string[] args, string input = "")
    {
        var output = new StringWriter(); var errors = new StringWriter();
        int code = await new AdminCommands(Vault, new AdminClient(transport), new StringReader(input), output, errors).RunAsync(args);
        return (code, output.ToString() + errors);
    }
    private void Populate() { var store = Vault.Load(); store.Profiles[0].Server = Access(); Vault.Save(store); }

    [Fact]
    public async Task CredentialsCanBeCheckedBeforeTrustButUnconfirmedKeysCannotAuthorizeTransport()
    {
        var access = Access(); access.HostKey = "";
        access.ValidateCredentials();
        Assert.Throws<ProfileEditException>(() => access.Validate());
        var transport = new Transport();
        await Assert.ThrowsAsync<ProfileEditException>(() => new AdminClient(transport).RunAsync(access, AdminOperation.List()));
        Assert.Empty(transport.Calls);
    }

    [Theory]
    [InlineData("https://invalid.example", 22)]
    [InlineData("valid.example", 0)]
    [InlineData("valid.example", 65536)]
    public void InvalidFirstContactTargetsAreRejectedBeforeNetwork(string host, int port) =>
        Assert.Throws<ProfileEditException>(() => { _ = SshHostKeyProbe.ReadAsync(host, port); });

    [Fact]
    public async Task ConfigurationPersistsThroughProtectedAtomicVaultWithoutNetwork()
    {
        var transport = new Transport();
        Assert.Equal(0, (await Run(transport, ["server-config", "1", "--stdin"], JsonSerializer.Serialize(Access()))).Code);
        Assert.Equal(Access().MainPassword, Vault.Load().Profiles[0].Server!.MainPassword);
        Assert.DoesNotContain(Access().MainPassword, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"))));
        Assert.Null(ProfileEdits.Copy(Vault.Load(), 0, 1).Profiles[1].Server);
        Assert.Equal(0, (await Run(transport, ["server-forget", "1", "--confirm"])).Code);
        Assert.Null(Vault.Load().Profiles[0].Server); Assert.Empty(transport.Calls);
    }
    [Theory]
    [InlineData("server", "1", "delete", "Дом")]
    [InlineData("server", "1", "delete", "Дом", "--confirm", "extra")]
    [InlineData("server", "1", "create", "Дом", "366", "--confirm")]
    [InlineData("server", "1", "expiry", "Дом", "-1", "--confirm")]
    [InlineData("server", "1", "ports", "Дом", "1,2,65536", "--confirm")]
    [InlineData("server", "1", "password", "Дом", "argv-secret", "--confirm")]
    [InlineData("server", "1", "arbitrary-command")]
    [InlineData("server-config", "1", "argv-secret")]
    [InlineData("server-forget", "1")]
    public async Task InvalidCommandDoesNotLoadVaultOrConnect(params string[] args)
    {
        var transport = new Transport(); var result = await Run(transport, args);
        Assert.Equal(2, result.Code); Assert.Empty(transport.Calls); Assert.False(Directory.Exists(directory)); Assert.DoesNotContain("argv-secret", result.Text);
    }
    [Theory]
    [InlineData("{\"Host\":null}")]
    [InlineData("{\"Command\":\"malicious\"}")]
    public async Task InvalidConfigurationDoesNotOverwriteExistingAccess(string input)
    {
        Populate(); byte[] before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"));
        Assert.Equal(2, (await Run(new(), ["server-config", "1", "--stdin"], input)).Code);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
    }
    [Fact]
    public async Task LabelsMustResolveUniquelyAndNoClientPasswordsAppearInOutput()
    {
        Populate(); var transport = new Transport { Reply = _ => Response(Client(), Client(password: "RSTUVWXYZabcdefg")) };
        var result = await Run(transport, ["server", "1", "delete", "Дом", "--confirm"]);
        Assert.Equal(2, result.Code); Assert.Single(transport.Calls); Assert.Equal("list", transport.Calls[0].Name);
        var list = await Run(transport, ["server", "1", "list"]);
        Assert.Equal(0, list.Code); Assert.Contains("Дом", list.Text); Assert.DoesNotContain(ClientPassword, list.Text); Assert.DoesNotContain("fixture_hash", list.Text);
    }
    [Theory]
    [InlineData("delete")][InlineData("unbind")][InlineData("activate")][InlineData("deactivate")]
    public async Task ConfirmedActionSelectsTheExactClientAndRunsOnce(string action)
    {
        Populate(); var transport = new Transport { Reply = op => op.Name == "list" ? Response(Client()) : Encoding.UTF8.GetBytes("{\"ok\":true}") };
        Assert.Equal(0, (await Run(transport, ["server", "1", action, "Дом", "--confirm"])).Code);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Equal(new[] { action, "--password", ClientPassword }, transport.Calls[1].Arguments);
    }

    [Theory]
    [InlineData("@Иван_1-# [дом] * `a` \\ &<>")]
    [InlineData("-")]
    public async Task RenameKeepsClientLabelAndPasswordAsSeparateArguments(string label)
    {
        Populate();
        var transport = new Transport { Reply = op => op.Name == "list" ? Response(Client()) : Encoding.UTF8.GetBytes("{\"ok\":true}") };
        Assert.Equal(0, (await Run(transport, ["server", "1", "rename", "Дом", label, "--confirm"])).Code);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Equal(new[] { "set-label", "--password", ClientPassword, "--label", label }, transport.Calls[1].Arguments);
    }
    [Fact]
    public async Task AmbiguousMutationIsNotRetriedAndUsesDistinctExitCode()
    {
        Populate(); var transport = new Transport { Reply = _ => Encoding.UTF8.GetBytes("broken-secret-response") };
        var result = await Run(transport, ["server", "1", "create", "Дом", "30", "--confirm"]);
        Assert.Equal(4, result.Code); Assert.Single(transport.Calls); Assert.DoesNotContain("broken-secret", result.Text);
    }
    [Fact]
    public async Task ServerRejectionIsSanitizedAndNotRetried()
    {
        Populate(); var transport = new Transport { Reply = _ => Encoding.UTF8.GetBytes("{\"ok\":false,\"message\":\"secret-from-server\"}") };
        var result = await Run(transport, ["server", "1", "create", "Дом", "30", "--confirm"]);
        Assert.Equal(1, result.Code); Assert.Single(transport.Calls); Assert.DoesNotContain("secret-from-server", result.Text);
    }
    [Fact]
    public async Task ExportImportUsesExistingAndroidClientFormatAndRefusesOverwrite()
    {
        Populate(); string path = Path.Combine(directory, "client.wdtt");
        var transport = new Transport { Reply = op => op.Name == "list" ? Response(Client()) : JsonSerializer.SerializeToUtf8Bytes(new { ok = true, password = Client() }) };
        var exported = await Run(transport, ["server", "1", "export", "Дом", path, "--include-secrets"]);
        Assert.Equal(0, exported.Code); Assert.DoesNotContain(ClientPassword, exported.Text);
        Assert.Equal(ClientPassword, TransferDocuments.DecodeClient(File.ReadAllText(path)).Password);
        transport.Calls.Clear(); Assert.Equal(1, (await Run(transport, ["server", "1", "export", "Дом", path, "--include-secrets"])).Code); Assert.Empty(transport.Calls);
        Assert.Equal(0, (await Run(transport, ["server", "1", "import", path, "57000,57001,9001", "--confirm"])).Code);
        Assert.Single(transport.Calls); Assert.Equal("create", transport.Calls[0].Name); Assert.Contains("--client-password", transport.Calls[0].Arguments);
    }
    [Fact]
    public void OwnerCannotBePresentedAsOrdinaryClient()
    {
        Assert.Throws<InvalidDataException>(() => AdminReply.Parse(Response(Client(password: Access().MainPassword)), AdminOperation.List(), Access().MainPassword));
    }
    [Theory]
    [InlineData("{}")] [InlineData("{\"ok\":true}")] [InlineData("{\"ok\":\"true\"}")]
    [InlineData("{\"ok\":true,\"server\":{},\"passwords\":{}}")]
    public void InvalidListResponsesAreRejected(string json) => Assert.Throws<InvalidDataException>(() => AdminReply.Parse(Encoding.UTF8.GetBytes(json), AdminOperation.List(), "owner"));
    [Theory]
    [InlineData("admin_socket_unavailable: private-detail", "server_unavailable")]
    [InlineData("prefix admin_socket_unavailable: private-detail", "rejected")]
    [InlineData("admin_socket_unavailable", "rejected")]
    [InlineData("ADMIN_SOCKET_UNAVAILABLE: private-detail", "rejected")]
    [InlineData("private-detail: неверный главный пароль", "rejected")]
    [InlineData("главный пароль администратора не совпадает", "main_password")]
    [InlineData("главный пароль администратора не совпадает private-detail", "rejected")]
    [InlineData("no_passwords_json: private-detail", "config_missing")]
    [InlineData("bad_passwords_json: private-detail", "config_invalid")]
    [InlineData("клиент с таким паролем уже существует", "client_exists")]
    [InlineData("клиент с таким паролем уже существует private-detail", "rejected")]
    [InlineData("пароль не найден", "client_missing")]
    [InlineData("пароль клиента не должен совпадать с главным паролем", "client_owner_password")]
    [InlineData("новый пароль совпадает с текущим", "client_password_unchanged")]
    [InlineData("срок импортируемого клиента уже истёк", "client_expired")]
    [InlineData("срок действия клиента истёк", "client_expired")]
    [InlineData(null, "rejected")]
    public void ServerReadinessErrorUsesOnlyExactKnownPrefixAndHidesRemoteMessage(string? message, string code)
    {
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message });
        var error = Assert.Throws<AdminException>(() => AdminReply.Parse(response, AdminOperation.List(), "owner"));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("private-detail", error.Message);
    }
    [Theory]
    [InlineData("capacity_full", "capacity_full")]
    [InlineData("target_not_empty", "target_not_empty")]
    [InlineData("capacity_full-private-detail", "rejected")]
    public async Task StructuredClientRejectionIsSpecificAndNeverRetriesMutation(string code, string expected)
    {
        var transport = new Transport { Reply = _ => JsonSerializer.SerializeToUtf8Bytes(new { ok = false, code, message = "private-detail" }) };
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(transport).RunAsync(Access(), AdminOperation.Create("QA", 1), CancellationToken.None));
        Assert.Equal(expected, error.Code); Assert.DoesNotContain("private-detail", error.Message); Assert.Single(transport.Calls);
    }
    [Fact]
    public void AdminSocketFailureAfterMutatingCommandRemainsUncertain()
    {
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = "admin_socket_unavailable: private-detail" });
        var error = Assert.Throws<AdminException>(() => AdminReply.Parse(response, AdminOperation.CreateBackup(), "owner"));
        Assert.Equal("uncertain", error.Code); Assert.DoesNotContain("private-detail", error.Message);
    }
    [Fact]
    public void DetailsMustMatchTheRequestedClient()
    {
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(new { ok = true, password = Client() });
        Assert.Throws<InvalidDataException>(() => AdminReply.Parse(response, AdminOperation.Client("details", "another"), "owner"));
    }
    [Fact]
    public void ArbitraryRemoteTextCannotLeakKnownSecretsOrTerminalControls()
    {
        var reply = AdminReply.Parse(Response(Client("\u001b[31m" + ClientPassword + " owner-test-value")), AdminOperation.List(), Access().MainPassword);
        string text = reply.Describe(reply.Clients[0], Access());
        Assert.DoesNotContain(ClientPassword, text); Assert.DoesNotContain(Access().MainPassword, text); Assert.DoesNotContain('\u001b', text);
    }
    [Fact]
    public async Task ManagedProfileNeverUsesManualSshConfiguration()
    {
        Populate(); var store = Vault.Load(); store.Profiles[0].Managed = true; Vault.Save(store);
        var transport = new Transport(); Assert.Equal(2, (await Run(transport, ["server", "1", "list"])).Code); Assert.Empty(transport.Calls);
    }
    [Fact]
    public void SshAccessNeverEntersTransportRpcOrConnectionExport()
    {
        var store = new ProfileStore();
        store.Profiles[0].Connection = new() { Host = "203.0.113.17", Password = "connection-fixture", Hashes = "fixture_hash" };
        store.Profiles[0].Server = Access();
        string rpc = JsonSerializer.Serialize(RuntimeSettings.CreateStart(store, 0), PipeProtocol.Json);
        string link = ProfileEdits.ExportConnection(store, 0);
        foreach (string secret in new[] { Access().Password, Access().MainPassword, Access().HostKey })
        { Assert.DoesNotContain(secret, rpc); Assert.DoesNotContain(secret, link); }
        Assert.Null(ProfileEdits.ImportConnection(store, 0, store.Profiles[0].Connection).Profiles[0].Server);
        Assert.Equal(Access().MainPassword, store.Profiles[0].Server!.MainPassword);
    }
    [Fact]
    public void ShellMetacharactersRemainSeparateStdinArguments()
    {
        var op = AdminOperation.Create("a';$(false)", 30); Assert.Contains("a';$(false)", op.Arguments);
        Assert.Equal("/usr/local/bin/wdtt-server admin --config-dir /etc/wdtt --request-stdin", SshAdminTransport.Command);
        Assert.DoesNotContain("false", SshAdminTransport.Command);
    }
    [Fact]
    public void CommandBuildersMatchTheCorpusExecutedByTheActualGoServer()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "admin-v1.json")));
        foreach (var step in corpus.RootElement.GetProperty("steps").EnumerateArray())
        {
            string kind = step.GetProperty("kind").GetString()!, password = step.GetProperty("password").GetString()!, value = step.GetProperty("value").GetString()!;
            AdminOperation operation = kind switch
            {
                "import" => AdminOperation.Import(new() { Password = password, Label = "Начало" }, "56000,56001,9000"),
                "list" => AdminOperation.List(), "backup-status" => AdminOperation.Backups(),
                _ => AdminOperation.Client(kind, password, value)
            };
            Assert.Equal(step.GetProperty("args").EnumerateArray().Select(x => x.GetString()!), operation.Arguments);
        }
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}

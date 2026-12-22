using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class AdminProfileTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wdtt-profiles-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(x => (byte)(x ^ 0x9a)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private ProfileRepository Vault => new(directory, new Protection());
    private static JsonObject Corpus() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "admin-v1.json")))!.AsObject();
    private static JsonObject State() => Corpus()["profile_state"]!.DeepClone().AsObject();
    private static JsonObject Owner()
    {
        var owner = Corpus()["owner_patch"]!.DeepClone().AsObject();
        owner["device_ids"] = new JsonArray("owner-device"); owner["updated_at"] = 1700000000; return owner;
    }
    private sealed class Transport : IAdminTransport
    {
        public readonly List<AdminOperation> Calls = [];
        public Func<AdminOperation, byte[]> Reply = Response;
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        { Calls.Add(operation); return Task.FromResult(Reply(operation)); }
    }
    private static byte[] Response(AdminOperation op)
    {
        var json = new JsonObject { ["ok"] = true, ["server"] = new JsonObject { ["admin_profile"] = Owner() } };
        var client = JsonSerializer.SerializeToNode(AdminTests.Client())!.AsObject(); client["bind_history"] = State()["bind_history"]!.DeepClone();
        if (op.Name == "list") json["passwords"] = new JsonArray(client);
        else if (op.Name != "update-admin-profile") json["password"] = client;
        if (op.Name == "export-client-state") json["client_state"] = State();
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }
    private async Task<(int Code, string Text)> Run(Transport transport, string[] args, string input = "")
    {
        var output = new StringWriter(); var errors = new StringWriter();
        int code = await new AdminCommands(Vault, new AdminClient(transport), new StringReader(input), output, errors).RunAsync(args);
        return (code, output.ToString() + errors);
    }
    private void Populate() { var store = Vault.Load(); store.Profiles[0].Server = AdminTests.Access(); Vault.Save(store); }
    [Fact]
    public void OwnerPatchMatchesActualServerCorpusAndDoesNotContainCredentialsOrDevices()
    {
        var corpus = Corpus(); var operation = AdminOperation.UpdateOwner(corpus["owner_patch"]!.ToJsonString());
        Assert.Equal(corpus["owner_args"]!.AsArray().Select(x => x!.GetValue<string>()), operation.Arguments);
        Assert.DoesNotContain("device_ids", string.Join(' ', operation.Arguments));
        Assert.Equal(new[] { "update-admin-profile", "--no-dns=false" }, AdminOperation.UpdateOwner("{\"no_dns\":false}").Arguments);
    }
    [Theory]
    [InlineData("{\"main_password\":\"secret\"}")][InlineData("{\"device_ids\":[]}")][InlineData("{\"workers_per_hash\":129}")]
    [InlineData("{\"no_dns\":\"false\"}")][InlineData("{\"vpn_dns_custom\":\"::1\"}")][InlineData("{\"protocol\":\"raw\"}")]
    [InlineData("{\"vpn_dns_selection\":\"unknown\"}")][InlineData("{\"listen_port\":0}")][InlineData("{}")]
    public void BadOwnerPatchIsRejected(string json) => Assert.ThrowsAny<Exception>(() => AdminOperation.UpdateOwner(json));
    [Fact]
    public void DuplicateOwnerFieldsAreRejected() => Assert.Throws<InvalidDataException>(() => AdminOperation.UpdateOwner("{\"no_dns\":true,\"no_dns\":false}"));
    [Fact]
    public void StatePreservesAllServerFieldsAndUsesStableOperationIdentity()
    {
        var json = State(); var state = AdminClientState.Parse(json.ToJsonString(), AdminTests.ClientPassword);
        var op = AdminOperation.ImportClientState(state);
        Assert.Equal("import-client-state", op.Name); Assert.Contains(state.OperationId, op.Arguments);
        string encoded = op.Arguments[^1].Replace('-', '+').Replace('_', '/'); encoded += new string('=', (4 - encoded.Length % 4) % 4);
        Assert.True(JsonNode.DeepEquals(json, JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)))));
        Assert.Equal(state.OperationId, AdminClientState.Parse(state.Json).OperationId);
        Assert.Equal(1, state.HistoryCount); Assert.Equal(2345, state.DownBytes);
        Assert.DoesNotContain(AdminTests.ClientPassword, state.ToString());
    }
    [Theory]
    [InlineData("version", "3")][InlineData("down_bytes", "-1")][InlineData("up_bytes", "1.5")]
    [InlineData("traffic", "[{}]")][InlineData("traffic", "[{\"date\":\"2026-02-30\"}]")]
    [InlineData("bind_history", "[null]")][InlineData("traffic_imports", "{\"\":{}}")]
    public void MalformedStateIsRejected(string name, string replacement)
    {
        var state = State(); state[name] = JsonNode.Parse(replacement);
        Assert.ThrowsAny<Exception>(() => AdminClientState.Parse(state.ToJsonString()));
    }
    [Fact]
    public void StateIdentityAndDuplicateKeysFailClosed()
    {
        Assert.Throws<InvalidDataException>(() => AdminClientState.Parse(State().ToJsonString(), "different"));
        Assert.Throws<InvalidDataException>(() => AdminClientState.Parse("{\"version\":1,\"version\":2}"));
        var state = State(); state["bind_history"] = new JsonArray(Enumerable.Range(0, 51).Select(_ => (JsonNode)new JsonObject()).ToArray());
        Assert.Throws<InvalidDataException>(() => AdminClientState.Parse(state.ToJsonString()));
    }
    [Fact]
    public async Task OversizedStdinIsRejectedBeforeTransportAndNotReportedAsAmbiguousMutation()
    {
        var state = State(); state["padding"] = new string('x', 60 * 1024);
        var op = AdminOperation.ImportClientState(AdminClientState.Parse(state.ToJsonString())); var transport = new Transport();
        await Assert.ThrowsAsync<ProfileEditException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), op));
        Assert.Empty(transport.Calls);
    }
    [Theory]
    [InlineData("owner-set")][InlineData("owner-apply")][InlineData("state-import")][InlineData("state-export")]
    public async Task MutationsAndSecretExportsRequireExplicitFlags(string action)
    {
        var transport = new Transport(); var result = await Run(transport, ["server", "1", action]);
        Assert.Equal(2, result.Code); Assert.Empty(transport.Calls); Assert.False(Directory.Exists(directory));
    }
    [Fact]
    public async Task ExportThenImportKeepsServerDocumentAndRefusesAccidentalOverwrite()
    {
        Populate(); var transport = new Transport(); string path = Path.Combine(directory, "state.json");
        var export = await Run(transport, ["server", "1", "state-export", "Дом", path, "--include-secrets"]);
        Assert.Equal(0, export.Code); Assert.True(JsonNode.DeepEquals(State(), JsonNode.Parse(File.ReadAllText(path))));
        Assert.DoesNotContain(AdminTests.ClientPassword, export.Text); transport.Calls.Clear();
        Assert.Equal(1, (await Run(transport, ["server", "1", "state-export", "Дом", path, "--include-secrets"])).Code); Assert.Empty(transport.Calls);
        Assert.Equal(0, (await Run(transport, ["server", "1", "state-import", "Дом", path, "--confirm"])).Code);
        Assert.Equal(new[] { "list", "import-client-state" }, transport.Calls.Select(x => x.Name));
        transport.Calls.Clear(); var wrong = State(); wrong["password"] = "RSTUVWXYZabcdefg"; File.WriteAllText(path, wrong.ToJsonString());
        Assert.Equal(2, (await Run(transport, ["server", "1", "state-import", "Дом", path, "--confirm"])).Code); Assert.Single(transport.Calls);
    }
    [Fact]
    public async Task OwnerAndHistoryDoNotDiscloseSecretsAndKeepOwnerSeparate()
    {
        Populate(); var transport = new Transport();
        foreach (var args in new[] { new[] { "server", "1", "owner" }, new[] { "server", "1", "history", "Дом" } })
        {
            var result = await Run(transport, args); Assert.Equal(0, result.Code);
            Assert.DoesNotContain(AdminTests.ClientPassword, result.Text); Assert.DoesNotContain("fixture_owner_hash_1234", result.Text);
            Assert.DoesNotContain("owner-device", result.Text);
        }
        Assert.Contains("Ноутбук", (await Run(transport, ["server", "1", "history", "Дом"])).Text);
    }
    [Fact]
    public async Task OwnerUpdateRunsOnceAndAmbiguousReplyDoesNotRetry()
    {
        Populate(); var transport = new Transport();
        Assert.Equal(0, (await Run(transport, ["server", "1", "owner-set", "--stdin", "--confirm"], "{\"profile_name\":\"Новое\"}")).Code);
        Assert.Single(transport.Calls); Assert.Equal(new[] { "update-admin-profile", "--profile-name", "Новое" }, transport.Calls[0].Arguments);
        transport.Calls.Clear(); transport.Reply = _ => "{}"u8.ToArray();
        Assert.Equal(4, (await Run(transport, ["server", "1", "owner-set", "--stdin", "--confirm"], "{\"no_dns\":true}")).Code); Assert.Single(transport.Calls);
    }
    private static AdminOwnerProfile LocalOwner(string dns = "custom", string custom = "1.1.1.1,8.8.8.8", string hashes = "fixture_owner_hash_1234", string name = "Владелец") => new() {
        Name = name, Hashes = hashes, SecondaryHash = "fixture_secondary_hash", Ports = "57000,57001,9000", ListenPort = 9001,
        Workers = 16, Protocol = "tcp", Sni = "example.org", NoDns = true, DnsSelection = dns, DnsCustom = custom, Devices = 2
    };
    private static ProfileStore LocalStore()
    {
        var store = new ProfileStore(); var p = store.Profiles[0]; p.Server = AdminTests.Access();
        p.Connection = new() { Host = "previous.example", Password = "old-password", Hashes = "old_hash", MaxWorkers = 9 };
        p.Mode = "vpn"; p.ProxyPort = 1081; p.Options.ProxyAuthentication = true;
        p.Options.ProxyUsername = "proxy-user"; p.Options.ProxyPassword = "proxy-secret";
        p.Options.Fingerprint = "chrome"; p.Options.HashFallback = false;
        p.Routing = new() { Mode = "exclude", Rules = ["192.0.2.0/24"], Dns = "8.8.8.8" };
        return store;
    }
    [Fact]
    public void LocalOwnerImportPreservesWindowsSettingsSshAndIdentityWithoutMutatingInputs()
    {
        var store = LocalStore(); string before = JsonSerializer.Serialize(store); var owner = LocalOwner();
        var candidate = owner.PrepareLocal(store, 0, "203.0.113.17", 18, "main"); var p = candidate.Profiles[0];
        Assert.Equal(before, JsonSerializer.Serialize(store)); Assert.Equal(store.DeviceId, candidate.DeviceId);
        Assert.Equal(store.StorageRevision, candidate.StorageRevision); Assert.Equal(store.SelectedSlot, candidate.SelectedSlot);
        Assert.Equal("Владелец", p.Name); Assert.Equal(owner.Hashes, p.Connection.Hashes);
        Assert.Equal(AdminTests.Access().MainPassword, p.Connection.Password); Assert.NotEqual(AdminTests.ClientPassword, p.Connection.Password);
        Assert.Equal(("203.0.113.17", 57000, 57001, 9001, 0), (p.Connection.Host, p.Connection.DtlsPort, p.Connection.WgPort, p.Connection.LocalPort, p.Connection.MaxWorkers));
        Assert.Equal(18, p.Workers); Assert.True(p.StreamOnly); Assert.Equal(owner.Sni, p.Sni);
        Assert.Equal("exclude", p.Routing.Mode); Assert.Equal(new[] { "192.0.2.0/24" }, p.Routing.Rules); Assert.Equal(owner.DnsCustom, p.Routing.Dns);
        Assert.Equal(JsonSerializer.Serialize(store.Profiles[0].Options), JsonSerializer.Serialize(p.Options)); Assert.Equal("vpn", p.Mode); Assert.Equal(1081, p.ProxyPort);
        Assert.Equal(JsonSerializer.Serialize(store.Profiles[0].Server), JsonSerializer.Serialize(p.Server)); Assert.NotSame(store.Profiles[0].Server, p.Server);
        Assert.Equal(JsonSerializer.Serialize(store.Profiles[1]), JsonSerializer.Serialize(candidate.Profiles[1]));
        Assert.Equal(JsonSerializer.Serialize(store.Profiles[2]), JsonSerializer.Serialize(candidate.Profiles[2]));
        Assert.Empty(p.Binding); Assert.False(p.Managed); Assert.Equal(store.DeviceId, RuntimeSettings.CreateStart(candidate, 0).DeviceId);
        string text = owner.DescribeLocal(candidate, 0, "main");
        foreach (string secret in new[] { owner.Hashes, owner.SecondaryHash, p.Connection.Password, p.Server!.Password, "old-password", "proxy-secret" }) Assert.DoesNotContain(secret, text);
        p.Routing.Rules[0] = "example.com"; Assert.Equal("192.0.2.0/24", store.Profiles[0].Routing.Rules[0]);
    }
    [Theory]
    [InlineData("profile", "")][InlineData("custom", "1.1.1.1,8.8.8.8")]
    [InlineData("cloudflare", "1.1.1.1,1.0.0.1")][InlineData("google", "8.8.8.8,8.8.4.4")]
    [InlineData("quad9", "9.9.9.9,149.112.112.112")][InlineData("adguard", "94.140.14.14,94.140.15.15")]
    [InlineData("xbox", "111.88.96.54,111.88.96.55")][InlineData("comss", "83.220.169.155,212.109.195.93")]
    [InlineData("", "8.8.8.8")]
    public void LocalOwnerDnsMatchesAndroidPresetsAndRetainsOmittedSelection(string selection, string expected)
        => Assert.Equal(expected, LocalOwner(selection).PrepareLocal(LocalStore(), 0, "example.org", 18, "main").Profiles[0].Routing.Dns);
    [Fact]
    public void SecondarySelectionIsExplicitAndEmptyMainCanBeSavedUntilHashesAreProvided()
    {
        var owner = LocalOwner(hashes: "", name: ""); var store = LocalStore(); store.Profiles[0].Name = "Мой профиль";
        var secondary = owner.PrepareLocal(store, 0, "example.org", 18, "secondary"); Assert.Equal(owner.SecondaryHash, secondary.Profiles[0].Connection.Hashes);
        var primary = owner.PrepareLocal(store, 0, "example.org", 18, "main"); Assert.Empty(primary.Profiles[0].Connection.Hashes);
        Assert.True(primary.Profiles[0].VkTeams); Assert.Empty(AutomaticStartupProfile.Problem(primary));
        primary.Profiles[0].VkTeams = false; Assert.Equal("Мой профиль", primary.Profiles[0].Name);
        Assert.Contains("В режиме «Без аккаунта» ВК-хеши не нужны.", owner.DescribeLocal(primary, 0, "main")); Assert.Throws<ArgumentException>(() => RuntimeSettings.CreateStart(primary, 0));
    }
    [Theory]
    [InlineData("unknown", "", "hash")][InlineData("custom", "127.0.0.1", "hash")][InlineData("custom", "::1", "hash")]
    [InlineData("profile", "", "bad|hash")][InlineData("profile", "", "a,b,c,d,e")]
    public void InvalidOwnerSettingsRefuseImportWithoutMutation(string selection, string dns, string hashes)
    {
        var store = LocalStore(); string before = JsonSerializer.Serialize(store);
        Assert.Throws<ProfileEditException>(() => LocalOwner(selection, dns, hashes).PrepareLocal(store, 0, "example.org", 18, "main"));
        Assert.Equal(before, JsonSerializer.Serialize(store));
    }
    [Fact]
    public void ManagedSlotsAndMissingSshRefuseOwnerImport()
    {
        var store = LocalStore(); store.Profiles[0].Managed = true;
        Assert.Throws<ProfileEditException>(() => LocalOwner().PrepareLocal(store, 0, "example.org", 18, "main"));
        store.Profiles[0].Managed = false; store.Profiles[0].Server = null;
        Assert.Throws<ProfileEditException>(() => LocalOwner().PrepareLocal(store, 0, "example.org", 18, "main"));
    }
    [Theory]
    [InlineData("https://example.org", "18", "main")][InlineData("example.org:56000", "18", "main")]
    [InlineData("example.org", "16", "main")][InlineData("example.org", "117", "main")]
    [InlineData("example.org", "18", "both")][InlineData("example.org", "1e1", "main")]
    public async Task InvalidLocalImportOptionsFailBeforeSshOrVault(string host, string workers, string hashes)
    {
        var transport = new Transport();
        Assert.Equal(2, (await Run(transport, ["server", "1", "owner-apply", host, workers, hashes, "--confirm"])).Code);
        Assert.Empty(transport.Calls); Assert.False(Directory.Exists(directory));
    }
    [Fact]
    public async Task OwnerPreviewDoesNotWriteAndApplyUsesOneReadOnlyCallWithoutSecretsInOutput()
    {
        Populate(); var transport = new Transport(); string path = Path.Combine(directory, "profiles.dpapi"); byte[] before = File.ReadAllBytes(path);
        var preview = await Run(transport, ["server", "1", "owner-preview", "example.org", "18", "main"]);
        Assert.Equal(0, preview.Code); Assert.Equal(before, File.ReadAllBytes(path)); Assert.Single(transport.Calls); Assert.False(transport.Calls[0].Mutating);
        transport.Calls.Clear(); var apply = await Run(transport, ["server", "1", "owner-apply", "example.org", "18", "main", "--confirm"]);
        Assert.Equal(0, apply.Code); Assert.Single(transport.Calls); Assert.False(transport.Calls[0].Mutating);
        var p = Vault.Load().Profiles[0]; Assert.Equal("example.org", p.Connection.Host); Assert.Equal(AdminTests.Access().MainPassword, p.Connection.Password);
        Assert.Equal("fixture_owner_hash_1234", p.Connection.Hashes); Assert.NotNull(p.Server);
        Assert.DoesNotContain(p.Connection.Password, preview.Text + apply.Text); Assert.DoesNotContain(p.Connection.Hashes, preview.Text + apply.Text);
    }
    [Fact]
    public async Task ConcurrentEditDuringOwnerReadRefusesOverwriteAndDoesNotRetry()
    {
        Populate(); var transport = new Transport { Reply = op => { var concurrent = Vault.Load(); concurrent.Profiles[0].Name = "Изменено параллельно"; Vault.Save(concurrent); return Response(op); } };
        var result = await Run(transport, ["server", "1", "owner-apply", "example.org", "18", "main", "--confirm"]);
        Assert.Equal(2, result.Code); Assert.Contains("Загрузить сохранённые настройки", result.Text); Assert.DoesNotContain("применён", result.Text);
        Assert.Single(transport.Calls); Assert.Equal("Изменено параллельно", Vault.Load().Profiles[0].Name); Assert.Empty(Vault.Load().Profiles[0].Connection.Host);
    }
    [Fact]
    public async Task CancellationAfterReadDoesNotSaveOrRetry()
    {
        Populate(); byte[] before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")); using var cancel = new CancellationTokenSource();
        var transport = new Transport { Reply = op => { cancel.Cancel(); return Response(op); } };
        int code = await new AdminCommands(Vault, new AdminClient(transport), TextReader.Null, TextWriter.Null, TextWriter.Null)
            .RunAsync(["server", "1", "owner-apply", "example.org", "18", "main", "--confirm"], cancel.Token);
        Assert.Equal(130, code); Assert.Single(transport.Calls); Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}

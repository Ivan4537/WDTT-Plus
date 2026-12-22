using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class HeadlessTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wdtt-cli-tests-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(x => (byte)(x ^ 0x9a)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private ProfileRepository Vault => new(directory, new Protection());
    private readonly List<RpcRequest> requests = [];
    private Task<RpcResponse> Rpc(RpcRequest request, CancellationToken token)
    {
        requests.Add(request); return Task.FromResult(new RpcResponse(PipeProtocol.Version, request.Id, true, "disconnected", new("disconnected", null, 1, "", "", [])));
    }
    private async Task<(int Exit, string Out, string Error)> Run(string[] args, string input = "", Func<RpcRequest, CancellationToken, Task<RpcResponse>>? rpc = null, CancellationToken token = default)
    {
        var output = new StringWriter(); var error = new StringWriter();
        int code = await new HeadlessCommands(Vault, rpc ?? Rpc, new StringReader(input), output, error).RunAsync(args, token);
        return (code, output.ToString(), error.ToString());
    }
    private void Populate()
    {
        var current = Vault.Load();
        Vault.Save(ProfileEdits.ImportConnection(current, 0, new() { Host = "203.0.113.17", Password = "cli-test-password", Hashes = "cli_hash", Name = "Исходный", MaxWorkers = 18 }));
    }
    [Fact]
    public async Task TrustedWifiConfigurationIsAtomicPrivateAndReachesTheService()
    {
        Populate();
        Assert.Equal(0, (await Run(["trusted-wifi", "1", "--stdin"], "{\"enabled\":true,\"ssids\":[\"Home,Guest\",\" Дом \"]}")).Exit);
        Assert.Equal(0, (await Run(["connect", "1"])).Exit);
        Assert.Equal(new[] { "Home,Guest", " Дом " }, requests.Last().Start!.TrustedNetworks.Ssids);
        byte[] before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"));
        foreach (string json in new[] { "{\"enabled\":true}", "{\"ssids\":[\"Home\",\"Home\"]}", "{\"ssids\":[null]}", "{\"ssids\":null}", "{\"path\":\"private.exe\"}" })
        {
            var result = await Run(["trusted-wifi", "1", "--stdin"], json);
            Assert.Equal(2, result.Exit); Assert.DoesNotContain("Home", result.Out + result.Error);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
        }
        Assert.DoesNotContain("Home", (await Run(["profiles", "--json"])).Out);
        Assert.Equal(2, (await Run(["trusted-wifi", "1", "Home"])).Exit);
    }
    [Fact]
    public async Task ResumeUsesTheSnapshotTicketAndFreshLocalSettingsWithoutImplicitRemoteConfirmation()
    {
        Populate(); var instance = Guid.NewGuid(); var ticket = Guid.NewGuid();
        requests.Clear();
        Task<RpcResponse> Pending(RpcRequest request, CancellationToken token)
        {
            requests.Add(request);
            return Task.FromResult(new RpcResponse(PipeProtocol.Version, request.Id, true, "trusted_resume_required",
                new("trusted_resume_required", 0, 1, "vpn", "Ethernet", [], InstanceId: instance, TrustedResumeTicket: ticket)));
        }
        Assert.Equal(0, (await Run(["resume", "1"], rpc: Pending)).Exit);
        Assert.Equal("resume_trusted", requests.Last().Operation); Assert.Equal(instance, requests.Last().Resume!.InstanceId);
        Assert.Equal(ticket, requests.Last().Resume!.Ticket); Assert.False(requests.Last().Start!.ConfirmRemoteDisconnect);
        Assert.Equal(0, (await Run(["resume", "1", "--allow-remote-disconnect"], rpc: Pending)).Exit);
        Assert.True(requests.Last().Start!.ConfirmRemoteDisconnect);
        int count = requests.Count;
        Assert.Equal(2, (await Run(["resume", "2"], rpc: Pending)).Exit); Assert.Equal(count + 1, requests.Count);
    }
    [Fact]
    public async Task WatchRestoresOneTicketAndCancellationDoesNotDisconnectTheService()
    {
        Populate(); using var stop = new CancellationTokenSource(); var ticket = Guid.NewGuid(); int statuses = 0;
        Task<RpcResponse> Watched(RpcRequest request, CancellationToken token)
        {
            requests.Add(request);
            if (request.Operation == "status" && ++statuses > 1) stop.Cancel();
            return Task.FromResult(new RpcResponse(PipeProtocol.Version, request.Id, true, "trusted_resume_required",
                new("trusted_resume_required", 0, 1, "vpn", "Ethernet", [], InstanceId: Guid.NewGuid(), TrustedResumeTicket: ticket)));
        }
        var result = await Run(["watch"], rpc: Watched, token: stop.Token);
        Assert.Equal(130, result.Exit); Assert.Single(requests, x => x.Operation == "resume_trusted");
        Assert.Equal(ticket, requests.Single(x => x.Resume != null).Resume!.Ticket);
        Assert.DoesNotContain(requests, x => x.Operation == "disconnect");
        Assert.False(requests.Single(x => x.Start != null).Start!.ConfirmRemoteDisconnect);
        Assert.DoesNotContain("synthetic", result.Out + result.Error);
    }
    [Fact]
    public async Task VpnRemoteConfirmationMustBeExplicitOnEachConnect()
    {
        Populate();
        Assert.Equal(0, (await Run(["set", "1", "mode", "vpn"])).Exit);
        Assert.Equal(0, (await Run(["connect", "1", "--allow-remote-disconnect"])).Exit);
        Assert.True(requests.Last().Start!.ConfirmRemoteDisconnect);
        Assert.Equal("vpn", requests.Last().Start!.Mode);
        Assert.Equal(0, (await Run(["connect", "1"])).Exit);
        Assert.False(requests.Last().Start!.ConfirmRemoteDisconnect);
        int count = requests.Count;
        Assert.Equal(2, (await Run(["check-hashes", "1", "--allow-remote-disconnect"])).Exit);
        Assert.Equal(count, requests.Count);
    }
    [Fact] public async Task RoutingSettingsReachServiceAndBadRulesPreserveStoredProfile()
    {
        Populate();
        Assert.Equal(0, (await Run(["set", "1", "routing-mode", "include"])).Exit);
        Assert.Equal(0, (await Run(["set", "1", "routing-rules", "192.0.2.0/24,Example.COM"])).Exit);
        Assert.Equal(0, (await Run(["set", "1", "routing-dns", "1.1.1.1, 8.8.8.8"])).Exit);
        Assert.Equal(0, (await Run(["connect", "1"])).Exit);
        var routing = requests.Last().Start!.Routing;
        Assert.Equal("include", routing.Mode); Assert.Equal(new[] { "192.0.2.0/24", "example.com" }, routing.Rules); Assert.Equal("1.1.1.1,8.8.8.8", routing.Dns);
        byte[] before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"));
        Assert.Equal(2, (await Run(["set", "1", "routing-rules", "192.0.2.10-192.0.2.1"])).Exit);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
        Assert.Equal(0, (await Run(["set", "1", "routing-mode", "all"])).Exit);
        Assert.Equal(new[] { "192.0.2.0/24", "example.com" }, Vault.Load().Profiles[0].Routing.Rules);
        Assert.Equal(0, (await Run(["connect", "1"])).Exit);
        Assert.Empty(requests.Last().Start!.Routing.Rules);
        Assert.Equal(0, (await Run(["set", "1", "routing-rules", ""])).Exit);
        Assert.Equal(0, (await Run(["set", "1", "routing-mode", "all"])).Exit);
    }
    [Theory]
    [InlineData("clear", "1")]
    [InlineData("copy", "1", "2")]
    [InlineData("rename", "0", "test")]
    [InlineData("connect", "4")]
    [InlineData("profiles", "unexpected")]
    [InlineData("status", "unexpected")]
    [InlineData("disconnect", "unexpected")]
    [InlineData("set-secret", "1", "password", "argv-secret")]
    [InlineData("export", "1", "destination")]
    [InlineData("import", "1", "-", "--replace", "--password-stdin")]
    public async Task InvalidCommandsDoNotCreateVaultOrCallService(params string[] args)
    {
        var result = await Run(args); Assert.Equal(2, result.Exit); Assert.Empty(requests);
        Assert.False(Directory.Exists(directory)); Assert.DoesNotContain("argv-secret", result.Error + result.Out);
    }
    [Fact]
    public async Task ProfileLifecycleUsesTheRealAtomicVaultAndPreservesIdentity()
    {
        Populate(); string identity = Vault.Load().DeviceId;
        Assert.Equal(0, (await Run(["rename", "1", "Дом"])).Exit);
        Assert.Equal(0, (await Run(["set", "1", "experiment", "standard"])).Exit);
        Assert.Equal(0, (await Run(["set-secret", "1", "proxy-user", "--stdin"], "test-user\n")).Exit);
        Assert.Equal(0, (await Run(["set-secret", "1", "proxy-password", "--stdin"], "stdin-test-secret\n")).Exit);
        Assert.Equal(0, (await Run(["set", "1", "proxy-auth", "true"])).Exit);
        Assert.Equal(0, (await Run(["copy", "1", "2", "--replace"])).Exit);
        Assert.Equal(0, (await Run(["select", "2"])).Exit);
        Assert.Equal(0, (await Run(["clear", "1", "--confirm"])).Exit);
        var store = Vault.Load(); Assert.Equal(identity, store.DeviceId); Assert.Equal(1, store.SelectedSlot);
        Assert.Empty(store.Profiles[0].Connection.Password); Assert.Equal("stdin-test-secret", store.Profiles[1].Options.ProxyPassword);
        Assert.Equal("standard", store.Profiles[1].Options.Experiment);
        var list = await Run(["profiles", "--json"]);
        Assert.Equal(0, list.Exit); Assert.Contains("Дом", JsonSerializer.Deserialize<JsonElement>(list.Out)[1].GetProperty("name").GetString());
        Assert.DoesNotContain("secret", list.Out); Assert.DoesNotContain("203.0.113", list.Out); Assert.DoesNotContain(identity, list.Out);
        Assert.Empty(requests);
    }
    [Theory]
    [InlineData("workers", "27")] [InlineData("workers", "9.5")] [InlineData("proxy-port", "9000")]
    [InlineData("proxy-mode", "unknown")] [InlineData("proxy-auth", "true")] [InlineData("stream-only", "yes")]
    [InlineData("fingerprint", "unsupported")] [InlineData("password", "must-use-stdin")]
    public async Task InvalidSettingLeavesOldStoreUntouched(string key, string value)
    {
        Populate();
        if (key == "proxy-auth")
        {
            var store = Vault.Load(); store.Profiles[0].Mode = "auto"; Vault.Save(store);
        }
        var before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"));
        Assert.Equal(2, (await Run(["set", "1", key, value])).Exit);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
    }
    [Fact]
    public async Task ImportExportAreExplicitAndNeverPrintTheLink()
    {
        Populate(); string file = Path.Combine(directory, "profile.wdtt");
        var exported = await Run(["export", "1", file, "--include-secrets"]);
        Assert.Equal(0, exported.Exit); Assert.DoesNotContain("cli-test-password", exported.Out + exported.Error);
        string content = File.ReadAllText(file);
        Assert.Equal(1, (await Run(["export", "1", file, "--include-secrets"])).Exit); Assert.Equal(content, File.ReadAllText(file));
        Assert.Equal(0, (await Run(["import", "3", file, "--replace"])).Exit);
        Assert.Equal("cli-test-password", Vault.Load().Profiles[2].Connection.Password);
        Assert.Equal(0, (await Run(["import", "2", "-", "--replace"], content)).Exit);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }
    [Fact]
    public async Task EncryptedAndroidImportSelectsOnlyTheRequestedConnection()
    {
        Populate(); string file = Path.Combine(directory, "settings.wdtt");
        string plain = """{"format":"wdtt-plus-admin-settings","version":1,"profiles":[{}, {"peer":"203.0.113.99","connectionPassword":"admin-import-test","vkHashes":"fixture_hash","deployPassword":"not-imported"},{"omitted":true}]}""";
        File.WriteAllText(file, TransferDocuments.Encrypt(plain, "test-file-password", TransferKind.AdminSettings, "20"));
        long revision = Vault.Load().StorageRevision;
        Assert.Equal(2, (await Run(["import", "1", file, "--replace", "--password-stdin"], "wrong-password\n")).Exit);
        Assert.Equal(revision, Vault.Load().StorageRevision);
        Assert.Equal(0, (await Run(["import", "1", file, "--replace", "--source", "2", "--password-stdin"], "test-file-password\n")).Exit);
        Assert.Equal("203.0.113.99", Vault.Load().Profiles[0].Connection.Host);
        Assert.DoesNotContain("not-imported", JsonSerializer.Serialize(Vault.Load()));
    }
    [Fact]
    public async Task ManagedProfilesCannotBeExportedCopiedEditedOrStarted()
    {
        Populate(); var store = Vault.Load(); store.Profiles[0].Managed = true; Vault.Save(store);
        foreach (string[] command in new[] { new[] { "connect", "1" }, ["check-hashes", "1"], ["copy", "1", "2", "--replace"], ["clear", "1", "--confirm"], ["export", "1", Path.Combine(directory, "forbidden.wdtt"), "--include-secrets"] })
            Assert.Equal(2, (await Run(command)).Exit);
        Assert.Empty(requests); Assert.False(File.Exists(Path.Combine(directory, "forbidden.wdtt")));
    }
    [Fact]
    public async Task ConnectAndHashCheckUseTheSameSettingsAndSecretChannel()
    {
        Populate(); await Run(["set", "1", "stream-only", "true"]);
        await Run(["connect", "1"]); await Run(["check-hashes", "1"]); await Run(["disconnect"]);
        Assert.Equal(new[] { "connect", "check_hashes", "disconnect" }, requests.Select(x => x.Operation));
        Assert.All(requests.Take(2), x => { Assert.True(x.Start!.StreamOnly); Assert.Equal("cli-test-password", x.Start.Connection.Password); });
        Assert.Null(requests[2].Start);
    }
    [Fact]
    public async Task ExceptionsAndFailedProbeDoNotLeakSecretsOrClaimSuccess()
    {
        var failed = await Run(["status"], rpc: (_, _) => throw new IOException("private-test-secret"));
        Assert.Equal(1, failed.Exit); Assert.DoesNotContain("private-test-secret", failed.Error);
        var probe = await Run(["probe"], rpc: (r, _) => Task.FromResult(new RpcResponse(2, r.Id, true, "proxy_ready", new("proxy_ready", 0, 1, "auto", "Ethernet", []), new(1, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), [new("http", "timeout", 10)]))));
        Assert.Equal(3, probe.Exit); Assert.Contains("время ожидания", probe.Out);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task VpnProbeUsesAllStagesAndRejectsExpiredSuccess(bool expired)
    {
        long at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (expired ? 121 : 0);
        var probe = await Run(["probe"], rpc: (r, _) => Task.FromResult(new RpcResponse(PipeProtocol.Version, r.Id, true, "vpn_ready",
            new("vpn_ready", 0, 1, "vpn", "Ethernet", [], VpnInterfaceIndex: 12),
            new(1, at, [new("dns_config", "dns_config_ok", 1), new("dns", "dns_ok", 1), new("route", "route_ok", 1), new("vpn", "https_ok", 2, 200)]))));
        Assert.Equal(expired ? 3 : 0, probe.Exit);
        Assert.Equal(!expired, probe.Out.Contains("VPN: HTTPS подтверждён"));
        if (expired) Assert.Contains("Предыдущая проверка подключения (устарела", probe.Out);
    }
    [Fact]
    public async Task CancelledOrInvalidUtf8ExportCannotDamageAnExistingFile()
    {
        Populate(); string file = Path.Combine(directory, "existing.txt"); File.WriteAllText(file, "keep-original");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalDocuments.WriteAsync(file, "new", true, cancelled.Token));
        await Assert.ThrowsAsync<System.Text.EncoderFallbackException>(() => LocalDocuments.WriteAsync(file, "\ud800", true));
        Assert.Equal("keep-original", File.ReadAllText(file)); Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}

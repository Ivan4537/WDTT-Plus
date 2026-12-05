using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ServerDeployTests
{
    private sealed class Transport(DeployBundle bundle) : IDeployTransport, IDeploySession
    {
        public byte[]? InitialDatabase;
        public int Opens, Uploads, Applies, Recoveries;
        private bool applied;
        public DeployInspection Plan => new("empty", "unknown", "none", "none", false, false, "none", new string('a', 64));
        public Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token)
        { Opens++; return Task.FromResult<IDeploySession>(this); }
        public Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token)
        { Uploads++; InitialDatabase = files["database.json"].ToArray(); return Task.CompletedTask; }
        public Task<string> RunAsync(string script, bool mutating, CancellationToken token)
        {
            if (script.EndsWith("inspect\n", StringComparison.Ordinal))
                return Task.FromResult(applied
                    ? $"WDTT_DEPLOY_V1|app|{DeployContract.ServerVersion}|{bundle.Hash}|{new string('b', 64)}|1|1|applying|{new string('c', 64)}\n"
                    : $"WDTT_DEPLOY_V1|empty|unknown|none|none|0|0|none|{Plan.Fingerprint}\n");
            if (script.Contains("echo WDTT_DEPLOY_APPLY=ok", StringComparison.Ordinal))
            { applied = true; Applies++; return Task.FromResult("WDTT_DEPLOY_APPLY=ok\nWDTT_DEPLOY_UNIT_SHA256=" + new string('b', 64) + "\n"); }
            if (script.Contains("echo WDTT_DEPLOY_COMMIT=ok", StringComparison.Ordinal)) return Task.FromResult("WDTT_DEPLOY_COMMIT=ok\n");
            if (script.Contains("echo WDTT_DEPLOY_FINALIZE=ok", StringComparison.Ordinal)) return Task.FromResult("WDTT_DEPLOY_FINALIZE=ok\n");
            if (script.Contains("lock\n[ ! -e \"$OWNERSHIP\" ]", StringComparison.Ordinal))
            { applied = false; Recoveries++; return Task.FromResult("WDTT_DEPLOY_ROLLBACK=ok\n"); }
            return Task.FromResult("");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class AdminTransport(int unavailableReplies = 0, bool rejected = false) : IAdminTransport
    {
        public int Calls;
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(rejected || Calls <= unavailableReplies
                ? JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = rejected ? "invalid credentials" : "admin_socket_unavailable: not ready" })
                : AdminTests.Response());
        }
    }
    private static DeployBundle Bundle()
    {
        byte[] binary = new byte[64];
        return new() { Binary = binary, Hash = Convert.ToHexStringLower(SHA256.HashData(binary)) };
    }
    [Theory]
    [InlineData(59980, 59980, "1.1.1.1", "разные UDP-порты")]
    [InlineData(59980, 59981, "https://1.1.1.1", "DNS IPv4")]
    [InlineData(59980, 59981, "1.1.1.1,", "DNS IPv4")]
    [InlineData(59980, 59981, "::1", "DNS IPv4")]
    [InlineData(0, 59981, "1.1.1.1", "Порты")]
    public async Task InvalidInstallSettingsDoNotOpenSshOrUploadAnything(int dtls, int wg, string dns, string detail)
    {
        var bundle = Bundle(); var transport = new Transport(bundle); var admin = new AdminTransport();
        var deploy = new ServerDeploy(transport, new AdminClient(admin)); var access = AdminTests.Access();
        var plan = await deploy.InspectAsync(access); transport.Opens = 0;
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, bundle, dtls, wg, 22, dns));
        Assert.Contains(detail, error.Message);
        Assert.Equal(0, transport.Opens); Assert.Equal(0, transport.Uploads); Assert.Equal(0, transport.Applies); Assert.Equal(0, admin.Calls);
    }
    [Fact]
    public async Task FreshReadinessWaitsForAdminSocketWithoutRepeatingInstallation()
    {
        var bundle = Bundle(); var transport = new Transport(bundle); var admin = new AdminTransport(unavailableReplies: 2);
        var deploy = new ServerDeploy(transport, new AdminClient(admin)); var access = AdminTests.Access();
        var result = await deploy.ApplyAsync(access, await deploy.InspectAsync(access), bundle, 59980, 59981, 22, "1.1.1.1");
        Assert.Equal(3, admin.Calls);
        Assert.Equal(1, transport.Uploads); Assert.Equal(1, transport.Applies); Assert.Equal(0, transport.Recoveries);
        Assert.Equal(2, transport.Opens); // Inspection + apply; successful cleanup reuses the verified session.
        Assert.True(ServerDeploy.MatchesTarget(access, result));
        Assert.True(result.Active); Assert.Equal("none", result.Transaction); Assert.Equal(bundle.Hash, result.BinaryHash);
    }
    [Fact]
    public async Task RejectedAdminRequestIsNotRetriedAndInstallationIsRecovered()
    {
        var bundle = Bundle(); var transport = new Transport(bundle); var admin = new AdminTransport(rejected: true);
        var deploy = new ServerDeploy(transport, new AdminClient(admin)); var access = AdminTests.Access();
        var plan = await deploy.InspectAsync(access);
        await Assert.ThrowsAsync<ProfileEditException>(() => deploy.ApplyAsync(access, plan, bundle, 59980, 59981, 22, "1.1.1.1"));
        Assert.Equal(1, admin.Calls); Assert.Equal(1, transport.Applies); Assert.Equal(1, transport.Recoveries);
    }
    [Fact]
    public async Task FreshUploadHasBothMandatoryServerCollectionsAndRequestedSettings()
    {
        var bundle = Bundle(); var transport = new Transport(bundle);
        var deploy = new ServerDeploy(transport, new AdminClient(new AdminTransport()));
        var access = AdminTests.Access(); var plan = await deploy.InspectAsync(access);
        await deploy.ApplyAsync(access, plan, bundle, 59980, 59981, 22, "1.1.1.1,9.9.9.9");
        Assert.Equal(1, transport.Uploads);
        using var database = JsonDocument.Parse(transport.InitialDatabase!);
        var value = database.RootElement;
        // Это обязательные поля текущего Go-сервера, включая пустую базу.
        foreach (string field in new[] { "passwords", "devices" })
        {
            Assert.Equal(JsonValueKind.Object, value.GetProperty(field).ValueKind);
            Assert.Empty(value.GetProperty(field).EnumerateObject());
        }
        Assert.Equal(access.MainPassword, value.GetProperty("main_password").GetString());
        Assert.Equal("59980,59981,9000", value.GetProperty("default_ports").GetString());
        Assert.Equal("1.1.1.1,9.9.9.9", value.GetProperty("dns").GetString());
        Assert.Equal(access.Host, value.GetProperty("public_ip").GetString());
        Assert.False(value.TryGetProperty("ssh_password", out _));
        Assert.False(value.TryGetProperty("private_key", out _));
    }
}

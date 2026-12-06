using System.Text;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RuntimeFeaturesTests
{
    [Fact]
    public void LocalRuntimeCompatibilityDoesNotConfirmTheRemoteConnection()
    {
        var state = new ServiceSnapshot("connecting", 0, 1, "socks5", "Ethernet", [], RuntimeVersion: RuntimeContract.Version);
        string report = DiagnosticReport.Build(state, null);
        Assert.Contains("Локальный транспорт: v" + RuntimeContract.Version + ", совместим со службой", report);
        Assert.Contains("Рабочий путь: не подтверждён", report);
        Assert.Contains("нет готового прокси", report);
        Assert.DoesNotContain("HTTPS подтверждён", report);
        Assert.DoesNotContain("начальный обмен проверен", report);
    }

    [Theory]
    [InlineData("auto", true)] [InlineData("wv", false)] [InlineData("rjs", true)]
    public void ConnectionMethodSurvivesProfileSerializationAndReachesNativeTransport(string mode, bool fast)
    {
        var store = ProfileEdits.ImportConnection(new(), 0, new() { Host = "vpn.example", Password = "test", Hashes = "test" });
        store.Profiles[0].VkTeams = false; // This case exercises the legacy anonymous provider.
        store.Profiles[0].Options.CaptchaMode = mode; store.Profiles[0].Options.VkCallsPreflight = fast;
        store = JsonSerializer.Deserialize<ProfileStore>(JsonSerializer.Serialize(store))!;
        var args = TransportStart.Arguments(RuntimeSettings.CreateStart(store, 0), 12, 0, "192.0.2.53").ToList();
        Assert.Equal(mode, args[args.IndexOf("-captcha-mode") + 1]); Assert.Contains("-vkcalls-preflight=" + fast.ToString().ToLowerInvariant(), args);
    }
    [Theory] [InlineData("")] [InlineData("unknown")] [InlineData("auto\n-peer")]
    public void RejectsInvalidCaptchaModeAtServiceBoundary(string mode)
    { var start = Start(); start.Options.CaptchaMode = mode; Assert.Throws<ArgumentException>(() => StartValidation.Validate(start)); }
    private static StartRequest Start()
    {
        var store = ProfileEdits.ImportConnection(new(), 0,
            new() { Host = "203.0.113.17", Password = "connection-test-secret", Hashes = "test_hash" });
        store.Profiles[0].VkTeams = false;
        store.Profiles[0].Mode = "auto"; // These cases exercise legacy hash/proxy options and events.
        return RuntimeSettings.CreateStart(store, 0);
    }
    [Fact]
    public void AdvancedOptionsReachCommonGoFlagsButCredentialsOnlyReachStdin()
    {
        var request = Start(); request.Options = new() { Experiment = "uplink", Fingerprint = "chrome", HashFallback = false,
            ConfigFirstStart = true, ProxyUdp = false, ProxyAuthentication = true, ProxyUsername = "proxy-test-user", ProxyPassword = "proxy-test-secret" };
        var args = TransportStart.Arguments(request, 12, 0, "192.0.2.53", checkHashes: true);
        foreach (string expected in new[] { "-check-hashes=true", "-hash-fallback=false", "-config-first-start=true", "-socks-udp=false", "-proxy-auth=false", "-socks-auth=false", "-http-auth=false", "uplink", "chrome" }) Assert.Contains(expected, args);
        var proxyArgs = TransportStart.Arguments(request, 12, 0, "192.0.2.53");
        foreach (string expected in new[] { "-proxy-auth=true", "-socks-auth=true", "-http-auth=true" }) Assert.Contains(expected, proxyArgs);
        string command = string.Join(' ', args);
        foreach (var value in new[] { request.Connection.Password, request.Connection.Hashes, request.Options.ProxyUsername, request.Options.ProxyPassword })
        { Assert.DoesNotContain(value, command); Assert.DoesNotContain(value, string.Join(' ', proxyArgs)); }
        string encoded = TransportStart.StartupLine(request).Split('|')[1].Replace('-', '+').Replace('_', '/');
        using var payload = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        Assert.Equal("proxy-test-user", payload.RootElement.GetProperty("socks_username").GetString());
        Assert.Equal("proxy-test-secret", payload.RootElement.GetProperty("socks_password").GetString());
        Assert.DoesNotContain("proxy-test", request.Options.ToString());
    }
    [Fact]
    public void DisabledProxyAuthDoesNotSendSavedCredentials()
    {
        var request = Start(); request.Options.ProxyUsername = "kept-user"; request.Options.ProxyPassword = "kept-password";
        string line = TransportStart.StartupLine(request);
        string encoded = line.Split('|')[1].Replace('-', '+').Replace('_', '/');
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        Assert.DoesNotContain("kept-", json);
    }
    [Theory]
    [InlineData("experiment", "custom")] [InlineData("fingerprint", "x\n-y")]
    [InlineData("user", "name:password")] [InlineData("password", "password\r\ninjected")]
    [InlineData("password", "")]
    public void ServiceBoundaryRejectsInvalidRuntimeOptions(string field, string value)
    {
        var request = Start(); request.Options.ProxyAuthentication = true; request.Options.ProxyUsername = "user"; request.Options.ProxyPassword = "password";
        switch (field) { case "experiment": request.Options.Experiment = value; break; case "fingerprint": request.Options.Fingerprint = value; break; case "user": request.Options.ProxyUsername = value; break; default: request.Options.ProxyPassword = value; break; }
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
    }
    [Fact]
    public void ProxyCredentialLimitsCountUtf8BytesAndTransportPortCannotCollide()
    {
        var request = Start(); request.Options.ProxyPassword = new string('Ж', 128);
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
        request.Options.ProxyPassword = ""; request.ProxyPort = request.Connection.LocalPort;
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
    }
    [Fact]
    public void OldProfileGetsCompatibleDefaultsAndCopyDoesNotCopyCapabilities()
    {
        var old = JsonSerializer.Deserialize<Profile>("{\"Slot\":0,\"Connection\":{}}")!;
        Assert.True(old.Options.ProxyUdp); Assert.True(old.Options.HashFallback); Assert.False(old.Options.ProxyAuthentication);
        Assert.True(old.Options.VkCallsPreflight); Assert.Equal("auto", old.Options.CaptchaMode);
        var store = new ProfileStore(); store.Profiles[0].Options.ProxyPassword = "copy-test-secret"; store.Profiles[0].CapabilityKey = "must-not-copy";
        var copy = ProfileEdits.Copy(store, 0, 1); copy.Profiles[1].Options.ProxyPassword = "new";
        Assert.Empty(copy.Profiles[1].CapabilityKey); Assert.Equal("copy-test-secret", store.Profiles[0].Options.ProxyPassword);
        var cleared = ProfileEdits.Clear(store, 0); Assert.Empty(cleared.Profiles[0].Options.ProxyPassword); Assert.Equal(store.DeviceId, cleared.DeviceId);
    }
    [Theory]
    [InlineData("PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false", "proxy_ready")]
    [InlineData("[CONNECTION] READY 1 tls-front", "path_ready")]
    [InlineData("[CONNECTION] TRY udp", "path_try")]
    [InlineData("[CONNECTION] PAUSED 10 2", "path_paused")]
    [InlineData("USER_INTERACTION_REQUIRED_V1|captcha", "interaction")]
    [InlineData("RUNTIME_ERROR_V1|underlay", "error")]
    public void RecognizesOnlyBoundedWholeRuntimeEvents(string line, string kind) => Assert.Equal(kind, RuntimeEvents.Parse(line, Start(), false)?.Kind);
    [Theory]
    [InlineData("PROXY_READY|auto|127.0.0.1:1081|udp=true|auth=false")]
    [InlineData("PROXY_READY|http|127.0.0.1:1080|udp=true|auth=false")]
    [InlineData("PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=true")]
    [InlineData("PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false|private-token")]
    [InlineData("prefix [CONNECTION] READY 1 udp")]
    [InlineData("[CONNECTION] READY 1 udp\nsecret")]
    [InlineData("USER_INTERACTION_REQUIRED_V1|secret")]
    [InlineData("HASH_CHECK_V1|1|ok")]
    public void ProviderTextCannotBecomeAStateTransition(string line) => Assert.Null(RuntimeEvents.Parse(line, Start(), false));
    [Fact]
    public void HashCheckProgressIsBoundedDoesNotReopenResultsAndKeepsCompletedEntriesOnCancel()
    {
        var progress = new HashCheckProgress(); progress.Reset(2);
        Assert.True(progress.Apply(RuntimeEvents.Parse("HASH_CHECK_START_V1|1", Start(), true)!));
        Assert.True(progress.Apply(RuntimeEvents.Parse("HASH_CHECK_V1|1|ok", Start(), true)!));
        Assert.False(progress.Apply(RuntimeEvents.Parse("HASH_CHECK_START_V1|1", Start(), true)!));
        Assert.False(progress.Apply(RuntimeEvents.Parse("HASH_CHECK_V1|4|ok", Start(), true)!));
        progress.Apply(RuntimeEvents.Parse("HASH_CHECK_START_V1|2", Start(), true)!); progress.Interrupt("captcha");
        Assert.Equal(new[] { "ok", "captcha" }, progress.Snapshot().Select(x => x.State)); Assert.True(progress.Complete);
        progress.Reset(2); progress.Interrupt("cancelled"); Assert.False(progress.Complete);
        Assert.All(progress.Snapshot(), x => Assert.Equal("cancelled", x.State));
        Assert.Null(RuntimeEvents.Parse("HASH_CHECK_V1|5|ok", Start(), true));
        Assert.Null(RuntimeEvents.Parse("HASH_CHECK_V1|1|secret", Start(), true));
    }
    [Fact]
    public void ReportDoesNotExposeUnknownPayloadsOrAnOldProbe()
    {
        var state = new ServiceSnapshot("private-test", 0, 2, "private-test", "private-test", [], TransportPath: "private-test", RuntimeVersion: "private-test", HashChecks: [new(1, "private-test")]);
        var check = new ProxyCheck(1, 0, [new("private-test", "https_ok", 1)]);
        string text = DiagnosticReport.Build(state, check);
        Assert.DoesNotContain("private-test", text); Assert.DoesNotContain("HTTPS подтверждён", text);
        Assert.Contains("нет актуальной проверки", text);
    }
    [Fact]
    public void AChangedTransportPathInvalidatesAnEarlierHttpsResult()
    {
        var snapshot = new ServiceSnapshot("proxy_ready", 1, 5, "socks5", "Ethernet", [], TransportEpoch: 2);
        var old = new ProxyCheck(5, 100, [new("socks5", "https_ok", 1)], 1);
        Assert.DoesNotContain("HTTPS подтверждён", DiagnosticReport.Build(snapshot, old));
        Assert.Contains("HTTPS подтверждён", DiagnosticReport.Build(snapshot, old with { TransportEpoch = 2 }, now: 100));
    }
    [Fact]
    public void RequestDoesNotCarryDisabledSavedCredentialsToTheService()
    {
        var store = ProfileEdits.ImportConnection(new(), 0, new() { Host = "203.0.113.17", Password = "test", Hashes = "test" });
        store.Profiles[0].Options.ProxyUsername = "saved-user"; store.Profiles[0].Options.ProxyPassword = "saved-secret";
        var start = RuntimeSettings.CreateStart(store, 0);
        Assert.Empty(start.Options.ProxyUsername); Assert.Empty(start.Options.ProxyPassword);
        Assert.Equal("saved-secret", store.Profiles[0].Options.ProxyPassword);
    }
}

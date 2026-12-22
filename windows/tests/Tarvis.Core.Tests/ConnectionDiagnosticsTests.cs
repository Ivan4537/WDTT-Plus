using System.Net;
using System.Net.Sockets;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionDiagnosticsTests
{
    private static readonly IPAddress Address = IPAddress.Parse("203.0.113.14");
    [Theory]
    [InlineData("connecting", 1, 2, 1)]
    [InlineData("vpn_ready", 1, 2, 1)]
    [InlineData("proxy_ready", 1, 2, 1)]
    [InlineData("error", 1, 2, 1)]
    [InlineData("vpn_conflict", 1, 2, 1)]
    [InlineData("stopping", 1, 2, 1)]
    [InlineData("disconnected", 1, 2, 2)]
    [InlineData("other_user_active", 1, 2, 2)]
    [InlineData("vpn_ready", null, 2, 2)]
    [InlineData("error", 7, 2, 2)]
    public void ReportUsesOperationProfileIncludingFailedAttemptsAndFallsBackWhenInactive(string state, int? operationSlot, int selected, int expected)
    {
        var snapshot = new ServiceSnapshot(state, operationSlot, 1, "vpn", "Ethernet", []);
        Assert.Equal(expected, ConnectionDiagnostics.ReportSlot(snapshot, selected));
    }

    [Fact]
    public void MissingServiceReportUsesSelectedProfile() => Assert.Equal(2, ConnectionDiagnostics.ReportSlot(null, 2));

    [Fact]
    public async Task CheckSeparatesDnsConfigurationResolutionRoutesAndHttps()
    {
        var network = new Network();
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Equal(new[] { "dns_config_ok", "dns_ok", "route_ok", "https_ok" }, results.Select(x => x.Code));
        Assert.True(ConnectionDiagnostics.Successful(results));
        Assert.Equal(new[] { Address }, network.Sent);
    }
    [Theory]
    [InlineData("dns_config_missing")] [InlineData("dns_route_mismatch")] [InlineData("dns_config_unavailable")]
    public async Task BrokenVpnDnsNeverStartsGlobalResolutionOrHttps(string code)
    {
        var network = new Network { Configuration = code };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Equal(code, results[0].Code);
        Assert.Equal(0, network.Resolutions); Assert.Empty(network.Sent);
        Assert.False(ConnectionDiagnostics.Successful(results));
    }
    [Fact]
    public async Task DnsFailureCannotBecomeAnHttpFailureOrExposeExceptionText()
    {
        var network = new Network { ResolveError = new IOException("private host https://secret.invalid/?token=test-secret") };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Contains(results, x => x.Protocol == "dns" && x.Code == "dns_failed");
        Assert.Contains(results, x => x.Protocol == "vpn" && x.Code == "not_checked");
        Assert.Empty(network.Sent);
        string report = DiagnosticReport.Build(State(), new(4, 1000, results, 3), now: 1000);
        Assert.DoesNotContain("test-secret", report); Assert.DoesNotContain("secret.invalid", report);
    }
    [Theory]
    [InlineData("127.0.0.1")] [InlineData("10.0.0.1")] [InlineData("169.254.2.1")]
    [InlineData("192.168.1.1")] [InlineData("172.16.1.1")] [InlineData("100.64.1.1")]
    [InlineData("224.0.0.1")] [InlineData("0.0.0.0")] [InlineData("::1")]
    public async Task UnexpectedLocalOrIpv6DnsAnswerNeverReceivesHttps(string address)
    {
        var network = new Network { Addresses = [IPAddress.Parse(address)] };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Contains(results, x => x.Code == "dns_failed"); Assert.Empty(network.Sent);
    }
    [Theory]
    [InlineData(4u, "route_mismatch")] [InlineData(null, "route_unavailable")] [InlineData(0u, "route_unavailable")]
    public async Task MissingOrPhysicalRouteCannotSilentlyBypassTheVpn(uint? route, string code)
    {
        var network = new Network { Route = route };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Contains(results, x => x.Protocol == "route" && x.Code == code); Assert.Empty(network.Sent);
    }
    [Fact]
    public async Task SplitRoutingTestsOnlyAddressesCurrentlyUsingVpn()
    {
        var outside = IPAddress.Parse("203.0.113.15");
        var network = new Network { Addresses = [Address, outside], RouteFor = a => a.Equals(Address) ? 12u : 4u };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, true, default);
        Assert.Contains(results, x => x.Code == "route_split"); Assert.Equal(new[] { Address }, network.Sent);
        Assert.False(ConnectionDiagnostics.Successful(results));
        network = new Network { Route = 4 };
        results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, true, default);
        Assert.Contains(results, x => x.Code == "target_outside_vpn"); Assert.Empty(network.Sent);
    }
    [Fact]
    public async Task AddressesAreBoundedDeduplicatedAndHttpsErrorsRemainSeparate()
    {
        var network = new Network { Addresses = Enumerable.Repeat(Address, 100).ToArray(), HttpsCode = "http_status" };
        var results = await ConnectionDiagnostics.CheckVpnAsync(network, 12, false, default);
        Assert.Equal(new[] { Address }, network.Sent); Assert.Contains(results, x => x.Code == "dns_ok");
        Assert.Contains(results, x => x.Code == "http_status"); Assert.False(ConnectionDiagnostics.Successful(results));
    }
    [Fact]
    public async Task CallerCancellationStopsBeforeAnyNetworkWork()
    {
        var network = new Network();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConnectionDiagnostics.CheckVpnAsync(network, 12, false, cancellation.Token));
        Assert.Equal(0, network.Resolutions); Assert.Empty(network.Sent);
    }
    [Theory]
    [InlineData(1000, true)] [InlineData(880, true)] [InlineData(879, false)]
    [InlineData(1005, true)] [InlineData(1006, false)] [InlineData(0, false)] [InlineData(long.MaxValue, false)]
    public void ExpiredFutureAndMalformedTimesCannotKeepSuccessVisible(long timestamp, bool current)
    {
        var check = new ProxyCheck(4, timestamp, [new("vpn", "https_ok", 1, 200)], 3);
        Assert.Equal(current, ConnectionDiagnostics.IsCurrent(State(), check, 1000));
        string report = DiagnosticReport.Build(State(), check, now: 1000);
        Assert.Equal(current, report.Contains("VPN: HTTPS подтверждён"));
        if (!current && timestamp is > 0 and <= 1000)
        {
            Assert.Contains("Предыдущая проверка подключения (устарела", report);
            Assert.Contains("при предыдущей проверке: HTTPS подтверждён", report);
            Assert.True(ConnectionDiagnostics.IsForConnection(State(), check, 1000));
        }
    }
    [Fact]
    public void StateChangesInvalidateAllStagesAndUnknownValuesAreNotCopied()
    {
        var check = new ProxyCheck(4, 1000, [new("dns", "dns_ok", 1), new("route", "route_ok", 1), new("vpn", "https_ok", 2, 200), new("private-host", "private-token", 1)], 3);
        Assert.False(ConnectionDiagnostics.IsCurrent(State() with { Generation = 5 }, check, 1000));
        Assert.False(ConnectionDiagnostics.IsCurrent(State() with { TransportEpoch = 4 }, check, 1000));
        Assert.False(ConnectionDiagnostics.IsCurrent(State() with { State = "waiting_network" }, check, 1000));
        string report = DiagnosticReport.Build(State(), check, now: 1000);
        Assert.Contains("DNS Windows", report); Assert.Contains("Маршрут сайта", report);
        Assert.DoesNotContain("private-host", report); Assert.DoesNotContain("private-token", report);
    }
    private static ServiceSnapshot State() => new("vpn_ready", 0, 4, "vpn", "Ethernet", [], TransportEpoch: 3, VpnInterfaceIndex: 12);
    private sealed class Network : IVpnDiagnosticNetwork
    {
        public string Configuration = "dns_config_ok", HttpsCode = "https_ok";
        public IPAddress[] Addresses = [Address];
        public uint? Route = 12;
        public Func<IPAddress, uint?>? RouteFor;
        public Exception? ResolveError;
        public int Resolutions;
        public IPAddress[] Sent = [];
        public string DnsConfiguration(uint _) => Configuration;
        public Task<IPAddress[]> ResolveAsync(CancellationToken token)
        {
            Resolutions++;
            return ResolveError == null ? Task.FromResult(Addresses) : Task.FromException<IPAddress[]>(ResolveError);
        }
        public uint? BestInterface(IPAddress address) => RouteFor == null ? Route : RouteFor(address);
        public Task<ProbeResult> HttpsAsync(IReadOnlyList<IPAddress> addresses, CancellationToken token)
        {
            Sent = addresses.ToArray(); return Task.FromResult(new ProbeResult("vpn", HttpsCode, 1, 200));
        }
    }
}

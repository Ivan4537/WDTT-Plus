using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VpnTests
{
    private static StartRequest Request() => new() { Mode = "vpn", DeviceId = Guid.NewGuid().ToString("D"),
        Connection = new() { Host = "203.0.113.5", Password = "vpn-test-password", Hashes = "test_hash" } };
    [Fact]
    public void VpnRequiresAnExplicitNativeCapabilityBeforeSecrets()
    {
        Assert.False(RuntimeContract.IsCompatible($"WDTT_RUNTIME_V1|{RuntimeContract.Version}|development|startup=1|proxy=1", requireVpn: true));
        Assert.True(RuntimeContract.IsCompatible($"WDTT_RUNTIME_V1|{RuntimeContract.Version}|development|startup=1|proxy=1|vpn=1", requireVpn: true));
        Assert.False(RuntimeContract.IsCompatible($"WDTT_RUNTIME_V1|{RuntimeContract.Version}|development|startup=1|proxy=1|vpn=2", requireVpn: true));
        var args = TransportStart.Arguments(Request(), 4, 0, "192.0.2.53");
        Assert.Contains("vpn", args); Assert.Contains("-underlay-v4", args);
        Assert.DoesNotContain("vpn-test-password", string.Join(' ', args));
    }
    [Theory]
    [InlineData("VPN_READY_V1|14|ipv4|dns=1|firewall=1|ipv6=blocked", true)]
    [InlineData("VPN_READY_V1|0|ipv4|dns=1|firewall=1|ipv6=blocked", false)]
    [InlineData("VPN_READY_V1|16777216|ipv4|dns=1|firewall=1|ipv6=blocked", false)]
    [InlineData("VPN_READY_V1|14|ipv4|dns=0|firewall=1|ipv6=blocked", false)]
    [InlineData("VPN_READY_V1|14|ipv4|dns=1|firewall=0|ipv6=blocked", false)]
    [InlineData("VPN_READY_V1|14|ipv4|dns=1|firewall=1|ipv6=allowed", false)]
    [InlineData("error VPN_READY_V1|14|ipv4|dns=1|firewall=1|ipv6=blocked", false)]
    public void ReadyRequiresTheCompleteNetworkState(string line, bool accepted)
    {
        var start = Request();
        Assert.Equal(accepted, RuntimeEvents.Parse(line, start, false)?.Kind == "vpn_ready");
        Assert.Null(RuntimeEvents.Parse(line, start, true));
        start.Mode = "auto"; Assert.Null(RuntimeEvents.Parse(line, start, false));
    }
    [Fact]
    public void RemoteConfirmationIsNotPersistedInProfileAndDefaultsToFalse()
    {
        Assert.False(Request().ConfirmRemoteDisconnect);
        Assert.DoesNotContain("confirmRemoteDisconnect", JsonSerializer.Serialize(new ProfileStore(), PipeProtocol.Json));
        var start = Request(); start.ConfirmRemoteDisconnect = true;
        var copy = JsonSerializer.Deserialize<StartRequest>(JsonSerializer.Serialize(start, PipeProtocol.Json), PipeProtocol.Json)!;
        Assert.True(copy.ConfirmRemoteDisconnect);
    }
    [Fact]
    public void ReportDistinguishesConfiguredVpnFromTestedHttpsAndStaleResults()
    {
        var snapshot = new ServiceSnapshot("vpn_ready", 0, 7, "vpn", "Ethernet", [], VpnInterfaceIndex: 14);
        var check = new ProxyCheck(7, 123, [new("vpn", "https_ok", 25, 200)]);
        string report = DiagnosticReport.Build(snapshot, check, now: 123);
        Assert.Contains("IPv6 заблокирован", report); Assert.Contains("VPN: HTTPS подтверждён", report);
        Assert.DoesNotContain("HTTPS подтверждён", DiagnosticReport.Build(snapshot with { Generation = 8 }, check));
        Assert.DoesNotContain("HTTPS подтверждён", DiagnosticReport.Build(snapshot with { State = "disconnected" }, check));
    }
}

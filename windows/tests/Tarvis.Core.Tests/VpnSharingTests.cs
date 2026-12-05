using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VpnSharingTests
{
    [Theory]
    [InlineData("On", false, false, "sharing_hotspot_running")]
    [InlineData("On", true, true, "sharing_hotspot_running")]
    [InlineData("InTransition", false, false, "sharing_hotspot_busy")]
    [InlineData("Off", true, true, "sharing_hotspot_busy")]
    [InlineData("Off", false, true, "sharing_windows_in_use")]
    [InlineData("Off", false, false, "")]
    [InlineData("Unknown", false, false, "sharing_check_failed")]
    public void RunningHotspotIsNotMistakenForAnAvailableVpnSource(string state, bool clients, bool sharing, string issue)
    {
        Assert.Equal(issue, VpnSharingPolicy.MobileStartIssue(state, clients, sharing));
        if (issue.Length > 0) Assert.True(VpnSharingPolicy.KnownCode(issue));
    }

    [Fact]
    public void SavedWifiDirectChoiceSurvivesAdapterDisappearingWhileHotspotIsOff()
    {
        const string adapter = "a165a15b-5bad-4a38-a31a-bb2f706216f5";
        string saved = VpnSharingPolicy.SaveSelection(adapter, mobile: true);
        var target = VpnSharingPolicy.MobileTarget(saved);
        Assert.Equal(Guid.Parse(adapter), target);
        // Loading and saving without a live adapter must retain mobile mode.
        var request = Start();
        request.Options.VpnSharingInterface = VpnSharingPolicy.SaveSelection(target!.Value.ToString("D"), target != null);
        Assert.Equal(saved, request.Options.VpnSharingInterface);
        Assert.True(VpnSharingPolicy.Mobile(request));
        Assert.Equal(adapter, VpnSharingPolicy.SaveSelection(adapter, mobile: false));
        Assert.Null(VpnSharingPolicy.MobileTarget(VpnSharingPolicy.SaveSelection(VpnSharingPolicy.TunnelInterface, mobile: true)));
        Assert.Equal(VpnSharingPolicy.MobileHotspot, VpnSharingPolicy.SaveSelection(VpnSharingPolicy.MobileHotspot, mobile: true));
    }

    [Theory]
    [InlineData("192.168.137.1/24", "192.168.137.8", true)]
    [InlineData("192.168.137.1/24", "192.168.2.73", false)]
    [InlineData("192.168.137.1/16", "192.168.2.73", true)]
    [InlineData("10.8.0.1/24", "10.8.0.3", true)]
    [InlineData("10.8.0.1/32", "10.8.0.3", false)]
    public void GatewayDetectsOverlapsWithTheUnderlayAndTunnel(string network, string host, bool contains) =>
        Assert.Equal(contains, VpnSharingPolicy.Contains(network, host));
    [Fact]
    public void MobileHostPreferencePreservesAndSendsSplitHostRules()
    {
        var request = Start();
        request.Options.VpnSharingInterface = VpnSharingPolicy.MobileHotspot;
        Assert.False(request.Options.MobileUseHostVpn);
        request.Options.MobileUseHostVpn = true;
        request.Routing.Rules = ["example.org"];
        using var body = Payload(request);
        var routing = body.RootElement.GetProperty("routing");
        Assert.True(routing.GetProperty("mobile_host_vpn").GetBoolean());
        Assert.Equal("all", routing.GetProperty("mode").GetString());
        Assert.Empty(routing.GetProperty("rules").EnumerateArray());
        Assert.Equal("example.org", Assert.Single(request.Routing.Rules));
        Assert.True(JsonSerializer.Deserialize<StartRequest>(JsonSerializer.Serialize(request))!.Options.MobileUseHostVpn);
        foreach (string addressMode in new[] { "all", "include", "exclude" })
        foreach (string applicationMode in new[] { "all", "include", "exclude" })
        {
            request.Routing.Mode = addressMode;
            request.Routing.Applications.Mode = applicationMode;
            request.Routing.Applications.Paths = [@"C:\Apps\Browser.exe"];
            using var settings = Payload(request);
            var active = settings.RootElement.GetProperty("routing");
            Assert.Equal(addressMode, active.GetProperty("mode").GetString());
            Assert.Equal(applicationMode, active.GetProperty("applications").GetProperty("mode").GetString());
            Assert.True(active.GetProperty("mobile_host_vpn").GetBoolean());
        }
        request.Options.MobileUseHostVpn = false;
        VpnSharingPolicy.Validate(request);
        Assert.Equal("example.org", Assert.Single(request.Routing.Rules));
    }

    [Fact]
    public void PreparedMobileTunnelIsDistinctFromAConnectedHost()
    {
        var request = Start();
        request.Options.VpnSharingInterface = VpnSharingPolicy.MobileHotspot;
        Assert.Null(RuntimeEvents.Parse("MOBILE_TUN_V1|19", request, false));
        request.Options.MobileUseHostVpn = true;
        Assert.Equal("mobile_tunnel", RuntimeEvents.Parse("MOBILE_TUN_V1|19", request, false)?.Kind);
        Assert.Null(RuntimeEvents.Parse("MOBILE_TUN_V1|16777216", request, false));
        Assert.Null(RuntimeEvents.Parse("MOBILE_TUN_V1|19", request, true));
        Assert.Equal("error", RuntimeEvents.Parse("VPN_ERROR_V1|host_dns", request, false)?.Kind);
        string hello = $"WDTT_RUNTIME_V1|{RuntimeContract.Version}|test|startup=1|proxy=1|vpn=1|routing=1|captcha=1|apps=2|lan=1|sharing=1|mobile=1|mobile_host=";
        Assert.True(RuntimeContract.IsCompatible(hello + "1", requireMobileHotspot: true));
        Assert.False(RuntimeContract.IsCompatible(hello + "1", requireMobileHostVpn: true));
        Assert.True(RuntimeContract.IsCompatible(hello + "2", requireMobileHotspot: true));
        Assert.False(RuntimeContract.IsCompatible(hello + "2", requireMobileHostVpn: true));
        Assert.True(RuntimeContract.IsCompatible(hello + "3", requireMobileHostVpn: true));
        Assert.False(RuntimeContract.IsCompatible(hello + "3", requireMobileHostRules: true));
        Assert.True(RuntimeContract.IsCompatible(hello + "4", requireMobileHostVpn: true, requireMobileHostRules: true));
        Assert.Equal(VpnSharingPolicy.Message("sharing_host_route"), RuntimeEvents.Parse("VPN_ERROR_V1|host_route", request, false)?.Message);
    }

    private static StartRequest Start() => new()
    {
        Mode = "vpn", DeviceId = Guid.NewGuid().ToString("D"),
        Connection = new() { Host = "example.invalid", Password = "fixture-password", Hashes = "fixture-hash" },
        Options = new() { VpnSharing = true, VpnSharingInterface = "a165a15b-5bad-4a38-a31a-bb2f706216f5", ProxyAccess = "both" }
    };
    private static JsonDocument Payload(StartRequest value, bool checkHashes = false)
    {
        string line = TransportStart.StartupLine(value, checkHashes)["START_CONFIG|".Length..].Replace('-', '+').Replace('_', '/');
        return JsonDocument.Parse(Convert.FromBase64String(line.PadRight((line.Length + 3) / 4 * 4, '=')));
    }
    [Fact]
    public void InactiveProxyCredentialsDoNotBlockVpnAndAreNotSentToItsNativeProcess()
    {
        var value = Start(); value.Options.ProxyAuthentication = true;
        value.Options.ProxyUsername = "wdttplus"; value.Options.ProxyPassword = "";
        StartValidation.Validate(value);
        Assert.Contains("-proxy-auth=false", TransportStart.Arguments(value, 12, 0, "192.0.2.53"));
        using var body = Payload(value);
        Assert.Equal("", body.RootElement.GetProperty("socks_username").GetString());
        Assert.True(value.Options.ProxyAuthentication); Assert.Equal("wdttplus", value.Options.ProxyUsername);
        value.Mode = "auto";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(value));
    }
    [Fact]
    public void HashChecksDoNotRequireProxyOrSharingNetworkConfiguration()
    {
        var value = Start(); value.Mode = "auto"; value.Options.ProxyAccess = "lan"; value.Options.ProxyAuthentication = true;
        value.Options.ProxyInterface = ""; value.Options.VpnSharingInterface = "";
        var arguments = TransportStart.Arguments(value, 12, 0, "192.0.2.53", checkHashes: true);
        Assert.Contains("-proxy-auth=false", arguments);
        using var body = Payload(value, checkHashes: true);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("routing").ValueKind);
        Assert.Equal("", body.RootElement.GetProperty("socks_password").GetString());
    }
    [Fact]
    public void SharingUsesTypedStdinAndPreservesInactiveLists()
    {
        var value = Start(); value.Routing.Rules = ["192.0.2.1"]; value.Routing.Applications.Paths = [@"C:\fixture.exe"];
        StartValidation.Validate(value);
        string line = TransportStart.StartupLine(value)["START_CONFIG|".Length..].Replace('-', '+').Replace('_', '/');
        using var body = JsonDocument.Parse(Convert.FromBase64String(line.PadRight((line.Length + 3) / 4 * 4, '=')));
        Assert.Equal(value.Options.VpnSharingInterface, body.RootElement.GetProperty("routing").GetProperty("sharing_interface").GetString());
        Assert.Empty(body.RootElement.GetProperty("routing").GetProperty("rules").EnumerateArray());
        Assert.Equal("192.0.2.1", Assert.Single(value.Routing.Rules));
        Assert.Equal(@"C:\fixture.exe", Assert.Single(value.Routing.Applications.Paths));
        Assert.DoesNotContain(value.Options.VpnSharingInterface, string.Join(' ', TransportStart.Arguments(value, 12, 0, "192.0.2.53")));
    }
    [Theory]
    [InlineData("include", "all")] [InlineData("exclude", "all")] [InlineData("all", "include")] [InlineData("all", "exclude")]
    public void FullSharingCannotSilentlyIgnoreSelectiveRouting(string addressMode, string appMode)
    {
        var value = Start(); value.Routing.Mode = addressMode; value.Routing.Applications.Mode = appMode;
        Assert.Equal("sharing_full_routing_required", Assert.Throws<VpnSharingException>(() => VpnSharingPolicy.Validate(value)).Code);
        value.Mode = "auto"; VpnSharingPolicy.Validate(value); // Inactive VPN choice never breaks a proxy.
    }
    [Fact]
    public void UpstreamIsRejectedEvenWhenItsAddressLooksLikeAHotspot()
    {
        var network = new ProxyNetworkBinding(Guid.NewGuid().ToString("D"), "Fixture", "192.168.137.1", "192.168.137.0/24") { HasGateway = true };
        Assert.Equal("sharing_downstream_required", Assert.Throws<VpnSharingException>(() => VpnSharingPolicy.ValidateNetwork(network, false)).Code);
        Assert.Throws<VpnSharingException>(() => VpnSharingPolicy.ValidateNetwork(network with { HasGateway = false }, true));
        VpnSharingPolicy.ValidateNetwork(network with { HasGateway = false }, false);
    }
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void OnlyAnOwnedDownstreamMayResumeBeforeWindowsAssignsItsAddress(bool owned, bool gateway, bool underlay, bool allowed)
    {
        var network = new ProxyNetworkBinding(Guid.NewGuid().ToString("D"), "Devices", "", "") { HasGateway = gateway };
        if (allowed) VpnSharingPolicy.ValidateNetwork(network, underlay, resumeOwnedNetwork: owned);
        else Assert.Throws<VpnSharingException>(() => VpnSharingPolicy.ValidateNetwork(network, underlay, resumeOwnedNetwork: owned));
        Assert.Throws<VpnSharingException>(() => VpnSharingPolicy.ValidateNetwork(null, false, resumeOwnedNetwork: owned));
    }

    [Fact]
    public void MobileSharingUsesOnlyDnsHostRoutesAndItsOwnCapability()
    {
        var value = Start();
        var original = value.Routing;
        value.Options.VpnSharingInterface = VpnSharingPolicy.MobileHotspot;
        value.Routing = VpnSharingPolicy.MobileRouting("1.0.0.1,1.1.1.1");
        Assert.Equal("all", original.Mode);
        Assert.Equal(new[] { "1.0.0.1/32", "1.1.1.1/32" }, value.Routing.Rules);
        using var payload = Payload(value);
        var routing = payload.RootElement.GetProperty("routing");
        Assert.True(routing.GetProperty("mobile_hotspot").GetBoolean());
        Assert.Equal("", routing.GetProperty("sharing_interface").GetString());
        string old = $"WDTT_RUNTIME_V1|{RuntimeContract.Version}|development|startup=1|proxy=1|vpn=1|routing=1|captcha=1|apps=2|lan=1|sharing=1";
        Assert.False(RuntimeContract.IsCompatible(old, requireMobileHotspot: true));
        Assert.True(RuntimeContract.IsCompatible(old + "|mobile=1", requireMobileHotspot: true));
    }

    [Fact]
    public void SharingRequiresAnExplicitRuntimeCapability()
    {
        string previous = $"WDTT_RUNTIME_V1|{RuntimeContract.Version}|development|startup=1|proxy=1|vpn=1|routing=1|captcha=1|apps=2|lan=1";
        Assert.True(RuntimeContract.IsCompatible(previous, requireProxyLan: true));
        Assert.False(RuntimeContract.IsCompatible(previous, requireSharing: true));
        Assert.True(RuntimeContract.IsCompatible(previous + "|sharing=1", requireVpn: true, requireSharing: true));
        Assert.False(RuntimeContract.IsCompatible(previous + "|sharing=0", requireSharing: true));
    }
}

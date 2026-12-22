using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VpnCoexistenceTests
{
    private static VpnAdapter Tunnel(bool up = true, bool owned = false, uint index = 12) => new(index, up, false, "AmneziaWG Tunnel", owned);
    private static VpnRoute Default(uint index = 12) => new(index, 0, 0);

    [Theory]
    [InlineData("AmneziaWG Tunnel")]
    [InlineData("Wintun Userspace Tunnel")]
    [InlineData("WireGuard Tunnel")]
    [InlineData("TAP-Windows Adapter V9")]
    [InlineData("WAN Miniport (IKEv2)")]
    [InlineData("OpenVPN Data Channel Offload")]
    [InlineData("Meta Tunnel")]
    [InlineData("IP Tunnel")]
    public void RecognizesActiveDefaultRoutesOnVpnAdapters(string description)
        => Assert.True(VpnCoexistence.HasOtherFullTunnel([new(12, true, false, description)], [Default()]));

    [Fact] public void TwoHalfRoutesOnTheSameAdapterAlsoCaptureInternet()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel([Tunnel()], [new(12, 0, 128), new(12, 128, 128)]));
    [Fact] public void DownInstalledAdaptersAreNotAnActiveVpn()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel(up: false)], [Default()]));
    [Fact] public void AnUpAdapterWithoutInternetRoutesDoesNotBlock()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel()], []));
    [Fact] public void SplitRoutesDoNotClaimAFullTunnel()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel()], [new(12, 10, 255)]));
    [Fact] public void HalfRoutesOnDifferentAdaptersDoNotFormOneTunnel()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel(), Tunnel(index: 13)], [new(12, 0, 128), new(13, 128, 128)]));
    [Fact] public void BroadRoutesOnAnotherInterfaceDoNotCount()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel()], [Default(11)]));
    [Fact] public void OurOwnedTunnelNeverBlocksItself()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel(owned: true)], [Default()]));
    [Fact] public void OurCurrentInterfaceIndexIsAlsoExcluded()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([Tunnel()], [Default()], ownIndex: 12));
    [Fact] public void AHardwareEthernetWithVpnInItsNameIsNotBlocked()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([new(12, true, true, "VPN office Ethernet")], [Default()]));
    [Fact] public void HyperVHostInternetIsNotMistakenForVpn()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([new(12, true, false, "vEthernet Default Switch Hyper-V Virtual Ethernet Adapter")], [Default()]));

    [Fact] public void RadminFallbackDefaultDoesNotOwnInternet()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [new(17, true, false, "Famatech Radmin VPN Ethernet Adapter"), new(22, true, true, "Ethernet")],
            [new(17, 0, 0, 9257), new(22, 0, 0, 25), new(17, 26, 255, 257)]));
    [Fact] public void PreferredDefaultOnRadminIsStillAConflict()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [new(17, true, false, "Famatech Radmin VPN Ethernet Adapter"), new(22, true, true, "Ethernet")],
            [new(17, 0, 0, 10), new(22, 0, 0, 25)]));
    [Fact] public void AGenericTunnelWithOnlyAFallbackDefaultDoesNotBlock()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [new(17, true, false, "IP Tunnel"), new(22, true, true, "Ethernet")],
            [new(17, 0, 0, 200), new(22, 0, 0, 25)]));
    [Fact] public void EqualDefaultMetricsRemainAPossibleConflict()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")], [new(12, 0, 0, 25), new(22, 0, 0, 25)]));
    [Fact] public void HalfRoutesBeatAPhysicalDefaultRegardlessOfMetric()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")],
            [new(12, 0, 128, 9257), new(12, 128, 128, 9257), new(22, 0, 0, 25)]));
    [Fact] public void LessPreferredHalfRoutesDoNotOwnInternet()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")],
            [new(12, 0, 128, 200), new(12, 128, 128, 200), new(22, 0, 128, 25), new(22, 128, 128, 25)]));
    [Fact] public void PhysicalHalfRoutesBeatAVpnDefault()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")],
            [new(12, 0, 0, 1), new(22, 0, 128, 25), new(22, 128, 128, 25)]));
    [Fact] public void OneWinningHalfAndAFallbackDefaultDoNotOwnAllInternet()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")],
            [new(12, 0, 128, 200), new(12, 0, 0, 200), new(22, 0, 0, 25)]));
    [Fact] public void DownPhysicalRoutesCannotHideAnActiveVpn()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, false, true, "Ethernet")], [new(12, 0, 0, 200), new(22, 0, 0, 1)]));
    [Fact] public void OurPreferredDefaultCannotHideAnotherVpnAfterStartup()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), Tunnel(owned: true, index: 30)], [new(12, 0, 0, 25), new(30, 0, 0, 0)]));
    [Fact] public void OwnIndexIsIgnoredEvenWithoutAnOwnershipMarker()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), Tunnel(index: 30)], [new(12, 0, 0, 25), new(30, 0, 0, 0)], ownIndex: 30));
    [Fact] public void AnExplicitDnsHostRouteDoesNotTurnAFallbackIntoAFullVpn()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel(
            [Tunnel(), new(22, true, true, "Ethernet")],
            [new(12, 0, 0, 200), new(12, 0x09090909, uint.MaxValue, 0), new(22, 0, 0, 25)]));

    private static ServiceSnapshot Conflict() => new("vpn_conflict", 1, 3, "", "Ethernet", [], InstanceId: Guid.NewGuid());
    [Fact] public void ConflictMessageSurvivesStatusPollingUntilAnotherAction()
    {
        var state = Conflict(); var notices = new ConnectionNoticeState(); notices.Begin("Подключаемся…");
        Assert.Equal(VpnCoexistence.Message, notices.Update(state, false, "other_vpn_active")!.Text);
        Assert.Equal(VpnCoexistence.Message, notices.Update(state)!.Text);
        Assert.Null(notices.Update(state));
        Assert.Equal(VpnCoexistence.Message, ConnectionPresentation.Summary(state));
        Assert.False(ConnectionPresentation.CanStopRuntime(state));
        Assert.Equal("Правила VPN", ConnectionCorrections.Runtime("other_vpn_active", state, null, false).Section);
    }
    [Fact] public void StartupHasTheSameActionableReason()
        => Assert.Equal(VpnCoexistence.Message, AutomaticStartupConnection.Failed("other_vpn_active").Message);

    [Fact] public void IndependentSubnetRoutingCanCoexist()
        => Assert.False(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["10.8.0.0/24", "192.168.2.7/32", "192.168.2.205/32"] }));
    [Theory]
    [InlineData("all")]
    [InlineData("exclude")]
    [InlineData("include")]
    public void DefaultOrEmptyRulesAreNotASeparateSubnetTunnel(string mode)
        => Assert.True(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = mode }));
    [Fact] public void ADefaultRouteDisguisedAsAnIncludeListIsStillExclusive()
        => Assert.True(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["0.0.0.0/0"] }));
    [Fact] public void TwoHalfRoutesStillCaptureAllInternet()
        => Assert.True(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["0.0.0.0/1", "128.0.0.0/1"] }));
    [Fact] public void AnEntireIpv4RangeAlsoCapturesAllInternet()
        => Assert.True(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["0.0.0.0-255.255.255.255"] }));
    [Fact] public void APartialRangeAndDomainsDoNotCreateADefaultRoute()
        => Assert.False(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["10.0.0.1-10.0.0.254", "example.net"] }));
    [Theory]
    [InlineData("include")]
    [InlineData("exclude")]
    public void ApplicationRoutingCurrentlyNeedsExclusiveDefaultRoute(string mode)
        => Assert.True(VpnCoexistence.RequiresExclusiveRouting(new() { Mode = "include", Rules = ["10.8.0.0/24"], Applications = new() { Mode = mode, Paths = [@"C:\Tools\app.exe"] } }));
}

using Tarvis.Service;
using Tarvis.Protocol;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class VpnRebindTests
{
    [Fact]
    public void OnlyCurrentRegistrationRestoresReadinessOnce()
    {
        var rebind = new VpnRebind();
        Assert.False(rebind.Confirm("VPN_REBOUND_V1|1"));
        Assert.Equal("VPN_REBIND_V1|1|16|0|192.0.2.1", rebind.Begin(16, 0, "192.0.2.1"));
        Assert.Equal("VPN_REBIND_V1|2|34|34|fe80::1%34", rebind.Begin(34, 34, "fe80::1%34"));
        Assert.False(rebind.Confirm("VPN_REBOUND_V1|1"));
        Assert.False(rebind.Confirm("VPN_REBOUND_V1|2|extra"));
        Assert.True(rebind.Pending);
        Assert.True(rebind.Confirm("VPN_REBOUND_V1|2"));
        Assert.False(rebind.Pending);
        Assert.False(rebind.Confirm("VPN_REBOUND_V1|2"));
    }

    [Fact]
    public void RegistrationResumesOnlyThePausedNetworkOfThisProfile()
    {
        string network = Guid.NewGuid().ToString("D");
        var request = new StartRequest { Mode = "vpn", Options = new() { VpnSharing = true, VpnSharingInterface = network } };
        var lease = new VpnSharingSnapshot(Guid.NewGuid(), "paused", network, "LAN", "192.168.137.1");
        Assert.True(VpnRebind.ResumeSharing(request, lease));
        Assert.False(VpnRebind.ResumeSharing(request, lease with { State = "ready" }));
        Assert.False(VpnRebind.ResumeSharing(request, lease with { State = "error" }));
        Assert.False(VpnRebind.ResumeSharing(request, lease with { InterfaceId = Guid.NewGuid().ToString("D") }));
        Assert.True(VpnRebind.ResumeSharing(request, lease with { State = "preparing" }));
        request.Options.VpnSharing = false;
        Assert.False(VpnRebind.ResumeSharing(request, lease));
        request.Options.VpnSharing = true;
        request.Options.VpnSharingInterface = VpnSharingPolicy.MobileHotspot;
        var pending = lease with { State = "preparing", Code = "waiting_vpn" };
        Assert.True(VpnRebind.ResumeSharing(request, null, pending));
        Assert.False(VpnRebind.ResumeSharing(request, null, pending with { State = "ready" }));
        request.Options.MobileUseHostVpn = true;
        Assert.False(VpnRebind.ResumeSharing(request, null, pending));
        Assert.False(VpnRebind.ResumeSharing(request, lease));
    }

    [Fact]
    public void NewAccessNetworkMayOverlapTheExistingSharingSubnet()
    {
        var downstream = new SharingAddress(false, [new("192.168.137.1", 24)], []);
        Assert.False(SharingChange.Overlaps(downstream, ["10.0.2.15", "192.168.138.1"]));
        Assert.True(SharingChange.Overlaps(downstream, ["10.0.2.15", "192.168.137.50"]));
    }
}

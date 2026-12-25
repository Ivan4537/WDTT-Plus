using System.Runtime.InteropServices;
using System.Text;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class NetworkAccessTests
{
    private static NetworkAccessAdapter Adapter(uint type = 6, bool hardware = true, string bus = "") => new(12, type == 23 ? "Ppp" : type.ToString())
    {
        Up = true, MetadataAvailable = true, InterfaceType = type, Hardware = hardware, DeviceBus = bus,
        Addresses = ["192.0.2.10"], Dns = ["192.0.2.53"], IPv6Index = 12
    };
    private static NetworkAccessDecision Decide(NetworkAccessAdapter adapter, NetworkAccessRoute[]? routes = null)
        => Assert.Single(NetworkAccessPolicy.Evaluate([adapter], routes ?? [new(12, 25, "0.0.0.0")], []));

    [Theory]
    [InlineData(6)] [InlineData(71)] [InlineData(243)] [InlineData(244)] [InlineData(144)] [InlineData(62)]
    public void PhysicalAccessTypesUseAnOnLinkDefaultWithoutNCSI(int type)
        => Assert.True(Decide(Adapter((uint)type)).Eligible);

    [Theory]
    [InlineData("USB")] [InlineData("PCI")] [InlineData("BTHENUM")]
    public void TetheringAndGuestNicNeedNotHaveTheHardwareFlag(string bus)
        => Assert.True(Decide(Adapter(hardware: false, bus: bus)).Eligible);

    [Fact]
    public void UsbTetheringCompetesWithWifiButNotWithVpnRoutes()
    {
        var wifi = Adapter(71, bus: "PCI");
        var usb = Adapter(6, bus: "USB") with { Index = 17 };
        var tunnel = Adapter(53, false) with { Index = 18 };
        var own = tunnel with { Index = 20, Owned = true };
        NetworkAccessRoute[] routes = [
            new(wifi.Index, 50, "192.0.2.1"), new(usb.Index, 25, "192.0.2.2"),
            new(tunnel.Index, 5, "0.0.0.0"), new(own.Index, 1, "0.0.0.0")
        ];
        // Windows can retain a default route after the link or address disappears.
        uint? Select(params NetworkAccessAdapter[] links) =>
            NetworkAccessPolicy.Select(NetworkAccessPolicy.Evaluate(links, routes, []))?.Adapter.Index;

        Assert.Equal(wifi.Index, Select(tunnel, wifi));
        Assert.Equal(usb.Index, Select(tunnel, wifi, usb));
        Assert.Equal(usb.Index, Select(own, wifi with { Up = false }, usb));
        Assert.Equal(wifi.Index, Select(usb with { Addresses = [] }, wifi, tunnel));
        Assert.Equal(wifi.Index, Select(wifi, usb with { Up = false }));
    }

    [Theory]
    [InlineData(243)] [InlineData(244)]
    public void CellularInterfacesNeedNotHaveTheEthernetOrHardwareFlags(int type)
        => Assert.True(Decide(Adapter((uint)type, hardware: false)).Eligible);

    [Theory]
    [InlineData("PPPoE", RasAccessKind.Broadband, true)]
    [InlineData("modem", RasAccessKind.Modem, true)]
    [InlineData("VPN", RasAccessKind.Vpn, false)]
    [InlineData("unknown", RasAccessKind.Unknown, false)]
    public void WindowsRasRecordIdentifiesPppAccess(string deviceType, RasAccessKind expected, bool eligible)
    {
        // Build a RASCONNW record from the Windows SDK offsets, independent of the managed layout.
        int size = 1380 + IntPtr.Size;
        Assert.Equal(size, Marshal.SizeOf<RasConnection>());
        var record = new byte[size];
        BitConverter.GetBytes(size).CopyTo(record, 0);
        BitConverter.GetBytes(1234).CopyTo(record, 4);
        Encoding.Unicode.GetBytes(deviceType).CopyTo(record, 4 + IntPtr.Size + 257 * 2);
        var pin = GCHandle.Alloc(record, GCHandleType.Pinned);
        try
        {
            var connection = Marshal.PtrToStructure<RasConnection>(pin.AddrOfPinnedObject());
            Assert.Equal((nint)1234, connection.Handle);
            Assert.Equal(expected, connection.Kind);
            Assert.Equal(eligible, Decide(Adapter(23, false) with { Ras = connection.Kind }).Eligible);
        }
        finally { pin.Free(); }
    }

    [Theory]
    [InlineData(RasAccessKind.Modem)] [InlineData(RasAccessKind.Broadband)]
    public void PppAccessMustBeConfirmedByRas(RasAccessKind kind)
        => Assert.True(Decide(Adapter(23, false) with { Ras = kind }).Eligible);

    [Theory]
    [InlineData(RasAccessKind.Unknown)] [InlineData(RasAccessKind.Vpn)]
    public void RenamingAPppVpnCannotMakeItAnUplink(RasAccessKind kind)
        => Assert.False(Decide(Adapter(23, false) with { Ras = kind, Description = "Home internet" }).Eligible);

    [Fact]
    public void UnknownVirtualEthernetIsNotAProviderFallback()
        => Assert.False(Decide(Adapter(hardware: false)).Eligible);
    [Fact]
    public void VpnDeviceCannotEscapeThroughAParentInterface()
    {
        var physical = Adapter() with { Index = 17 };
        var tunnel = Adapter(hardware: false) with { Description = "WireGuard Tunnel" };
        Assert.False(NetworkAccessPolicy.IsAccess(tunnel, [physical, tunnel], [(12, 17)]));
    }
    [Fact]
    public void LayeredEthernetUsesOsStackEvidenceAndHandlesCycles()
    {
        var physical = Adapter() with { Index = 17 };
        var bridge = Adapter(209, false);
        Assert.True(NetworkAccessPolicy.IsAccess(bridge, [physical, bridge], [(12, 17)]));
        Assert.False(NetworkAccessPolicy.IsAccess(bridge, [bridge], [(12, 12)]));
    }
    [Fact]
    public void OurVpnIsExcludedEvenIfItsMetadataLooksLikeHardware()
        => Assert.Equal("own_vpn", Decide(Adapter() with { Owned = true }).Reason);
    [Fact]
    public void AnUnrelatedDriverFailureDoesNotHideTheWorkingModem()
    {
        var broken = Adapter() with { Index = 3, MetadataAvailable = false };
        var modem = Adapter(243, false);
        Assert.Equal(12U, NetworkAccessPolicy.Select(NetworkAccessPolicy.Evaluate([broken, modem], [new(3, 1, "192.0.2.1"), new(12, 25, "0.0.0.0")], []))!.Adapter.Index);
    }
    [Fact]
    public void MetricAndIndexGiveStableSelectionAcrossEnumerationOrder()
    {
        var first = Adapter() with { Index = 10 };
        var second = Adapter(243, false);
        NetworkAccessRoute[] routes = [new(12, 25, "0.0.0.0"), new(10, 10, "192.0.2.1")];
        Assert.Equal(10U, NetworkAccessPolicy.Select(NetworkAccessPolicy.Evaluate([second, first], routes, []))!.Adapter.Index);
        Assert.Equal(12U, NetworkAccessPolicy.Select(NetworkAccessPolicy.Evaluate([first with { Up = false }, second], routes, []))!.Adapter.Index);
    }
    [Theory]
    [InlineData("0.0.0.0")] [InlineData("127.0.0.1")] [InlineData("169.254.1.1")] [InlineData("224.0.0.1")]
    public void InvalidOrSelfAssignedIpv4HasASpecificReason(string address)
        => Assert.Equal("ipv4_required", Decide(Adapter() with { Addresses = [address] }).Reason);
    [Fact]
    public void MissingDnsAndRouteAreNotReportedAsAbsentHardware()
    {
        Assert.Equal("dns_required", Decide(Adapter() with { Dns = [] }).Reason);
        Assert.Equal("default_route_required", Decide(Adapter(), []).Reason);
    }
    [Fact]
    public void Ipv6DnsIsUsableOnlyOnTheBoundDualStackInterface()
    {
        var adapter = Adapter() with { Dns = ["fe80::53%12"] };
        Assert.True(Decide(adapter).Eligible);
        Assert.Equal("dns_required", Decide(adapter with { IPv6Index = 0 }).Reason);
    }
    [Theory]
    [InlineData("127.0.0.1")] [InlineData("0.0.0.0")] [InlineData("::1")] [InlineData("::")] [InlineData("ff02::1")]
    [InlineData("fec0:0:0:ffff::1")] [InlineData("fec0:0:0:ffff::2%12")] [InlineData("fec0:0:0:ffff::3")]
    public void ALocalOrMulticastResolverCannotBecomeAnUnboundFallback(string dns)
        => Assert.Equal("dns_required", Decide(Adapter() with { Dns = [dns] }).Reason);
    [Fact]
    public void LogsReportsAndNoticesKeepTheActualReason()
    {
        var snapshot = new ServiceSnapshot("waiting_network", 0, 7, "vpn", "Ppp", [new LogEntry(1, "info", "Нет маршрута IPv4 по умолчанию", 1, 0) { Code = "network_access" }]);
        Assert.Equal("Нет маршрута IPv4 по умолчанию", ConnectionPresentation.Summary(snapshot));
        Assert.Contains("PPPoE / модем", DiagnosticReport.Build(snapshot, null));
        Assert.Contains("Нет маршрута IPv4 по умолчанию", DiagnosticReport.Build(snapshot, null));
        var notices = new ConnectionNoticeState(); notices.Begin("Подключение…");
        Assert.Contains("Нет маршрута IPv4 по умолчанию", notices.Update(snapshot)!.Text);
        Assert.DoesNotContain("Нет маршрута IPv4", ConnectionPresentation.Summary(snapshot with { Slot = 1 }));
    }
    [Fact]
    public void TransportKeepsIpv6DnsScopedToTheSelectedInterface()
    {
        var store = new ProfileStore(); store.Validate();
        store.Profiles[0].Connection.Host = "vpn.example";
        store.Profiles[0].Connection.Password = "test-password";
        var request = RuntimeSettings.CreateStart(store, 0);
        Assert.Contains("fe80::53%12", TransportStart.Arguments(request, 12, 12, "fe80::53%12"));
        Assert.Throws<ArgumentException>(() => TransportStart.Arguments(request, 12, 0, "fe80::53%12"));
    }
    [Fact]
    public void RasVpnDetectionDoesNotDependOnItsDisplayName()
        => Assert.True(VpnCoexistence.HasOtherFullTunnel([new VpnAdapter(12, true, false, "Office") { KnownVpn = true }], [new(12, 0, 0, 10)]));
    [Fact]
    public void AConfirmedModemIsNotMistakenForAVpn()
        => Assert.False(VpnCoexistence.HasOtherFullTunnel([new VpnAdapter(12, true, false, "VPN branded modem") { AccessConnection = true }], [new(12, 0, 0, 10)]));
}

using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ProxyNetworkPresentationTests
{
    [Fact]
    public void SharingStartupWaitsForTheChosenAdapterEvenWhenAnotherHotspotIsReady()
    {
        var chosen = new ProxyNetworkBinding("usb", "Wi-Fi", "", "") { Kind = "hotspot", State = "no_address" };
        var ready = chosen with { Address = "172.21.45.1", State = "ready", AllowedCidr = "172.21.45.0/24" };
        var other = ready with { InterfaceId = "internal" };
        Assert.Empty(ProxyNetworkPresentation.ReadySharingChoice("usb", [other]));
        Assert.Empty(ProxyNetworkPresentation.ReadySharingChoice("usb", [chosen, other]));
        Assert.Empty(ProxyNetworkPresentation.ReadySharingChoice("usb", [ready with { HasGateway = true }, other]));
        Assert.Equal("usb", ProxyNetworkPresentation.ReadySharingChoice("usb", [ready, other]));
        Assert.Equal("internal", ProxyNetworkPresentation.ReadySharingChoice("", [chosen, other]));
        Assert.Empty(ProxyNetworkPresentation.ReadySharingChoice("", [ready, other]));
    }

    [Fact]
    public void Manual_destination_survives_usb_removal_and_another_hotspot_appearing()
    {
        var builtIn = new ProxyNetworkBinding("built-in", "Wi-Fi", "10.42.0.1", "10.42.0.0/24") { Kind = "hotspot" };
        var usb = builtIn with { InterfaceId = "usb", Name = "External Wi-Fi" };
        const string selected = "usb";
        Assert.Equal(selected, ProxyNetworkPresentation.PreserveOrChooseHotspot(selected, [builtIn, usb]));
        Assert.Equal(selected, ProxyNetworkPresentation.PreserveOrChooseHotspot(selected, [builtIn]));
        Assert.Equal(selected, ProxyNetworkPresentation.PreserveOrChooseHotspot(selected, []));
        Assert.Equal(selected, ProxyNetworkPresentation.PreserveOrChooseHotspot(selected, [usb with { Name = "Renamed", Address = "", State = "no_address" }]));
    }

    [Fact]
    public void Automatic_destination_follows_windows_role_for_either_wifi_adapter()
    {
        var builtIn = new ProxyNetworkBinding("built-in", "Wi-Fi", "10.42.0.1", "10.42.0.0/24");
        var usb = builtIn with { InterfaceId = "usb", Name = "USB Wi-Fi" };
        Assert.Equal("usb", ProxyNetworkPresentation.PreserveOrChooseHotspot("", [builtIn, usb with { Kind = "hotspot" }]));
        Assert.Equal("built-in", ProxyNetworkPresentation.PreserveOrChooseHotspot("", [usb, builtIn with { Kind = "hotspot" }]));
        Assert.Empty(ProxyNetworkPresentation.PreserveOrChooseHotspot("", [usb with { Kind = "hotspot" }, builtIn with { Kind = "hotspot" }]));
        Assert.Empty(ProxyNetworkPresentation.PreserveOrChooseHotspot("", [usb with { Kind = "virtual" }]));
    }

    [Fact]
    public void Hotspot_selection_uses_windows_role_not_a_name_or_common_address()
    {
        var ordinary = new ProxyNetworkBinding("other", "Подключение по локальной сети* 2", "192.168.137.1", "192.168.137.0/24");
        var hotspot = new ProxyNetworkBinding("wifi", "Renamed adapter", "10.42.12.1", "10.42.12.0/24") { Kind = "hotspot" };
        Assert.Empty(ProxyNetworkPresentation.HotspotChoice([ordinary]));
        Assert.Equal("wifi", ProxyNetworkPresentation.HotspotChoice([ordinary, hotspot]));
        Assert.Empty(ProxyNetworkPresentation.HotspotChoice([hotspot, hotspot with { InterfaceId = "second" }]));
    }

    [Fact]
    public void Hotspot_selection_rejects_unavailable_or_upstream_adapters()
    {
        var network = new ProxyNetworkBinding("wifi", "Wi-Fi", "10.42.12.1", "10.42.12.0/24") { Kind = "hotspot" };
        Assert.Empty(ProxyNetworkPresentation.HotspotChoice([network with { HasGateway = true }]));
        Assert.Empty(ProxyNetworkPresentation.HotspotChoice([network with { State = "disconnected" }]));
        Assert.Empty(ProxyNetworkPresentation.HotspotChoice([network with { State = "no_address", Address = "" }]));
    }

    [Fact]
    public void Windows_sharing_destination_is_recommended_instead_of_upstream()
    {
        var upstream = new ProxyNetworkBinding("upstream", "Ethernet", "192.168.2.73", "192.168.2.0/24") { Kind = "upstream" };
        var hotspot = new ProxyNetworkBinding("hotspot", "Local connection 10", "10.42.0.1", "10.42.0.0/24") { Kind = "hotspot" };
        Assert.Equal("hotspot", ProxyNetworkPresentation.InitialChoice([upstream, hotspot]));
        Assert.StartsWith("Точка доступа Windows", ProxyNetworkPresentation.Label(hotspot));
        Assert.Contains("хот-споту", ProxyNetworkPresentation.Hint(upstream));
    }

    [Fact]
    public void Familiar_ip_does_not_prove_hotspot_and_multiple_candidates_need_manual_choice()
    {
        var first = new ProxyNetworkBinding("first", "Ethernet", "192.168.137.1", "192.168.137.0/24");
        var second = first with { InterfaceId = "second", Address = "192.168.42.1", AllowedCidr = "192.168.42.0/24" };
        Assert.Empty(ProxyNetworkPresentation.InitialChoice([first, second]));
        Assert.Empty(ProxyNetworkPresentation.InitialChoice([first with { Kind = "shared" }, second with { Kind = "shared" }]));
    }

    [Fact]
    public void Presentation_role_changes_do_not_restart_a_running_proxy()
    {
        var network = new ProxyNetworkBinding("network", "Ethernet", "192.168.42.1", "192.168.42.0/24");
        Assert.True(ProxyNetworking.SameBinding(network, network with { Kind = "shared", HasGateway = true }));
        Assert.False(ProxyNetworking.SameBinding(network, network with { Address = "192.168.42.2" }));
    }

    [Fact]
    public void Address_loss_keeps_identity_visible_but_never_recommends_a_new_connection()
    {
        var network = new ProxyNetworkBinding("hotspot", "Local connection 2", "", "") { Kind = "hotspot", State = "no_address" };
        Assert.Contains(network.Name, ProxyNetworkPresentation.Label(network));
        Assert.Contains("Нет адреса IPv4", ProxyNetworkPresentation.Label(network));
        Assert.False(ProxyNetworkPresentation.SharingDestination(network));
        Assert.False(ProxyNetworkPresentation.Ready(network));
        Assert.Empty(ProxyNetworkPresentation.InitialChoice([network]));
        Assert.Contains("IPv4", ProxyNetworkPresentation.Hint(network));
    }

    [Fact]
    public void A_stale_address_on_a_disconnected_adapter_is_not_ready()
    {
        var network = new ProxyNetworkBinding("hotspot", "Local connection 2", "192.168.137.1", "192.168.137.0/24") { State = "disconnected" };
        Assert.Contains("Нет подключения", ProxyNetworkPresentation.Label(network));
        Assert.False(ProxyNetworkPresentation.Ready(network));
        Assert.Empty(ProxyNetworkPresentation.InitialChoice([network]));
    }

    [Fact]
    public void Sharing_role_changes_preserve_the_windows_name_and_do_not_authorize_an_upstream()
    {
        var network = new ProxyNetworkBinding("id", "Local connection 2", "192.168.137.1", "192.168.137.0/24");
        foreach (string kind in new[] { "network", "hotspot", "shared", "upstream" })
            Assert.Contains(network.Name, ProxyNetworkPresentation.Label(network with { Kind = kind }));
        Assert.True(ProxyNetworkPresentation.SharingDestination(network));
        Assert.False(ProxyNetworkPresentation.SharingDestination(network with { Kind = "upstream" }));
        Assert.False(ProxyNetworkPresentation.SharingDestination(network with { HasGateway = true }));
    }
}

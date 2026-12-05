using System.Net.NetworkInformation;
using System.Net.Sockets;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class ProxyNetworks
{
    public static IReadOnlyList<ProxyNetworkBinding> Read(bool includeSharing = true, bool includeUnaddressed = false, bool includeUnavailable = false)
    {
        var result = new List<ProxyNetworkBinding>();
        IReadOnlyList<SharingConnection> sharing;
        try { sharing = includeSharing ? InternetSharing.Read() : []; }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or IOException or OperationCanceledException)
        { sharing = []; }
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            bool localNetwork = adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 ||
                adapter.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase);
            if ((!includeUnavailable && adapter.OperationalStatus != OperationalStatus.Up) || !localNetwork ||
                !Guid.TryParse(adapter.Id, out var id) ||
                new[] { "vpn", "wintun", "wireguard", "amnezia", "openvpn", "tap-windows", "tailscale", "nordlynx", "mullvad", "outline" }
                    .Any(marker => (adapter.Name + " " + adapter.Description).Contains(marker, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                // NDIS filter bindings can have their own GUID and Ethernet/Wi-Fi type.
                // Keep disconnected IPv4 adapters, including Wi-Fi Direct, available for selection.
                if (!adapter.Supports(NetworkInterfaceComponent.IPv4)) continue;
                foreach (var ip in adapter.GetIPProperties().UnicastAddresses.Where(value => value.Address.AddressFamily == AddressFamily.InterNetwork &&
                    ProxyNetworking.PrivateAddress(value.Address.ToString()) && value.PrefixLength is >= 8 and <= 30).OrderBy(value => value.Address.ToString(), StringComparer.Ordinal).Take(1).DefaultIfEmpty())
                {
                    if (ip == null && !includeUnaddressed && !includeUnavailable) continue;
                    string host = ip?.Address.ToString() ?? "";
                    var role = sharing.FirstOrDefault(value => value.Id == id);
                    bool isVirtual = new[] { "vmware", "virtualbox", "hyper-v" }.Any(marker => adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase));
                    string kind = role is { Enabled: true, Role: 1 } ? adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "hotspot" : "shared"
                        : role is { Enabled: true, Role: 0 } ? "upstream" : isVirtual ? "virtual" : "network";
                    result.Add(new(id.ToString("D"), adapter.Name, host, ip == null ? "" : ProxyNetworking.RestrictedCidr(host, ip.PrefixLength))
                    { Kind = kind, State = adapter.OperationalStatus != OperationalStatus.Up ? "disconnected" : ip == null ? "no_address" : "ready",
                        HasGateway = adapter.GetIPProperties().GatewayAddresses.Any(value => value.Address.AddressFamily == AddressFamily.InterNetwork && !value.Address.Equals(System.Net.IPAddress.Any)) });
                }
            }
            catch (NetworkInformationException) { } // The interface may disappear during enumeration.
        }
        return result.OrderBy(value => value.Kind is "hotspot" or "shared" ? 0 : value.Kind == "virtual" ? 2 : 1)
            .ThenBy(value => value.Name, StringComparer.CurrentCulture).ThenBy(value => value.InterfaceId, StringComparer.Ordinal).ToArray();
    }

    public static ProxyNetworkBinding? Find(string interfaceId, bool includeUnaddressed = false)
    {
        try { return Read(includeUnaddressed: includeUnaddressed).FirstOrDefault(value => value.InterfaceId == interfaceId); }
        catch (NetworkInformationException) { return null; }
    }
}

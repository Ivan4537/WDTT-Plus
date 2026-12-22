using System.Net;
using System.Net.Sockets;

namespace Tarvis.Core;

public enum RasAccessKind { Unknown, Modem, Broadband, Vpn }

// Facts obtained from Windows, not user-editable adapter aliases. Kept separate
// from native enumeration so modem/VPN/route changes can be tested without hardware.
public sealed record NetworkAccessAdapter(uint Index, string Type)
{
    public bool Up { get; init; }
    public bool MetadataAvailable { get; init; }
    public uint InterfaceType { get; init; }
    public bool Hardware { get; init; }
    public bool Connector { get; init; }
    public bool Filter { get; init; }
    public uint TunnelType { get; init; }
    public uint PhysicalMedium { get; init; }
    public string DeviceBus { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Owned { get; init; }
    public RasAccessKind Ras { get; init; }
    public uint IPv6Index { get; init; }
    public string[] Addresses { get; init; } = [];
    public string[] Dns { get; init; } = [];
}

public sealed record NetworkAccessRoute(uint Index, uint Metric, string Gateway);
public sealed record NetworkAccessDecision(NetworkAccessAdapter Adapter, string Reason, NetworkAccessRoute? Route, string? Dns)
{
    public bool Eligible => Reason == "ready";
}

public static class NetworkAccessPolicy
{
    public static bool LooksLikeVpn(string description) => new[] { "vpn", "tunnel", "wintun", "wireguard", "amnezia", "openvpn", "tap-windows", "tailscale", "nordlynx", "mullvad", "outline", "sstp", "pptp", "l2tp", "ikev2" }
        .Any(marker => description.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static bool IsAccess(NetworkAccessAdapter adapter, IReadOnlyList<NetworkAccessAdapter> adapters, IReadOnlyList<(uint Higher, uint Lower)> stack)
        => IsAccess(adapter, adapters, stack, []);

    private static bool IsAccess(NetworkAccessAdapter adapter, IReadOnlyList<NetworkAccessAdapter> adapters, IReadOnlyList<(uint Higher, uint Lower)> stack, HashSet<uint> visited)
    {
        if (!adapter.MetadataAvailable || adapter.Owned || adapter.Filter || adapter.TunnelType != 0 ||
            adapter.InterfaceType is 24 or 131 || adapter.Ras == RasAccessKind.Vpn || !visited.Add(adapter.Index) || visited.Count > 32) return false;
        if (!adapter.Hardware && LooksLikeVpn(adapter.Description)) return false;
        // PPP includes both access connections and VPNs: only RAS-confirmed
        // modem/PPPoE sessions may be used for direct provider traffic.
        if (adapter.InterfaceType == 23) return adapter.Ras is RasAccessKind.Modem or RasAccessKind.Broadband;
        if (adapter.InterfaceType is 243 or 244 || adapter.Hardware) return true;
        if (adapter.InterfaceType is not (6 or 71 or 144 or 209 or 135)) return false;
        if (adapter.Connector || adapter.PhysicalMedium is >= 1 and <= 18 ||
            adapter.DeviceBus is "USB" or "PCI" or "PCMCIA" or "SD" or "BTH" or "BTHENUM") return true;
        // VLAN/bridge/virtual-switch uplinks need a positively identified lower
        // access interface. An arbitrary virtual Ethernet/TAP is not a fallback.
        return stack.Where(row => row.Higher == adapter.Index && row.Lower != 0)
            .Any(row => adapters.FirstOrDefault(value => value.Index == row.Lower) is { } lower &&
                IsAccess(lower, adapters, stack, new(visited)));
    }

    public static IReadOnlyList<NetworkAccessDecision> Evaluate(IReadOnlyList<NetworkAccessAdapter> adapters, IReadOnlyList<NetworkAccessRoute> routes,
        IReadOnlyList<(uint Higher, uint Lower)> stack)
        => adapters.Select(adapter => Evaluate(adapter, adapters, routes, stack)).ToArray();

    private static NetworkAccessDecision Evaluate(NetworkAccessAdapter adapter, IReadOnlyList<NetworkAccessAdapter> adapters,
        IReadOnlyList<NetworkAccessRoute> routes, IReadOnlyList<(uint Higher, uint Lower)> stack)
    {
        var route = routes.Where(value => value.Index == adapter.Index).OrderBy(value => value.Metric).ThenBy(value => value.Gateway, StringComparer.Ordinal).FirstOrDefault();
        string? dns = adapter.Dns.Where(UsableDns).OrderBy(value => IPAddress.Parse(value).AddressFamily != AddressFamily.InterNetwork)
            .ThenBy(value => value, StringComparer.Ordinal).FirstOrDefault(value => IPAddress.Parse(value).AddressFamily == AddressFamily.InterNetwork || adapter.IPv6Index != 0);
        string reason = !adapter.Up ? "down" : adapter.Owned ? "own_vpn" : !adapter.MetadataAvailable ? "metadata_unavailable" :
            !IsAccess(adapter, adapters, stack) ? "not_access" : !adapter.Addresses.Any(UsableIPv4) ? "ipv4_required" :
            route == null ? "default_route_required" : dns == null ? "dns_required" : "ready";
        return new(adapter, reason, route, dns);
    }

    public static NetworkAccessDecision? Select(IEnumerable<NetworkAccessDecision> decisions) => decisions.Where(value => value.Eligible)
        .OrderBy(value => value.Route!.Metric).ThenBy(value => value.Adapter.Index).FirstOrDefault();

    public static bool UsableIPv4(string text) => IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
        !IPAddress.IsLoopback(ip) && ip.GetAddressBytes()[0] is > 0 and < 224 && ip.GetAddressBytes() is not [169, 254, _, _];

    public static bool UsableDns(string text) => IPAddress.TryParse(text, out var ip) && !IPAddress.IsLoopback(ip) &&
        !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6Multicast &&
        // Windows inserts these historical placeholders when no DNS is set.
        !IsPlaceholderDns(ip) &&
        (ip.AddressFamily != AddressFamily.InterNetwork || ip.GetAddressBytes()[0] is > 0 and < 224);

    private static bool IsPlaceholderDns(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetworkV6 &&
        ip.GetAddressBytes() is [0xfe, 0xc0, 0, 0, 0, 0, 0xff, 0xff, 0, 0, 0, 0, 0, 0, 0, >= 1 and <= 3];

    public static string Describe(string reason) => reason switch
    {
        "ready" => "Подходит для прямого подключения", "down" => "Интерфейс отключён или не подключён",
        "own_vpn" => "Адаптер VPN TARVIS", "metadata_unavailable" => "Windows не предоставила сведения об интерфейсе",
        "not_access" => "VPN, туннель или виртуальный интерфейс без подтверждённого подключения к провайдеру",
        "ipv4_required" => "Нет пригодного IPv4-адреса; текущему транспорту требуется IPv4",
        "default_route_required" => "Нет маршрута IPv4 по умолчанию", "dns_required" => "Нет доступного DNS на этом интерфейсе",
        _ => "Состояние не определено"
    };

    public static string InterfaceLabel(string type) => type switch
    {
        "Ethernet" => "Ethernet / USB-раздача", "Wireless80211" => "Wi-Fi", "Ppp" => "PPPoE / модем (PPP)",
        "Wwanpp" or "Wwanpp2" or "243" or "244" => "Мобильный модем (WWAN)",
        "GigabitEthernet" or "FastEthernetT" or "FastEthernetFx" or "Ethernet3Megabit" => "Ethernet",
        "IPOverAtm" or "Atm" => "Подключение ATM", "Slip" => "Последовательное подключение",
        "1394" => "IEEE 1394", "Bridge" or "209" => "Сетевой мост", "135" => "VLAN",
        _ => Enum.TryParse<System.Net.NetworkInformation.NetworkInterfaceType>(type, out var value) && Enum.IsDefined(value)
            ? value.ToString() : "не определено"
    };
}

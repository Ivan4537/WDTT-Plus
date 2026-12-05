using System.Net;
using System.Net.Sockets;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class OtherVpnActiveException() : InvalidOperationException("Another system VPN is active");

public sealed record VpnRoute(uint InterfaceIndex, uint Destination, uint Mask);
public sealed record VpnAdapter(uint Index, bool Up, bool Hardware, string Description, bool Owned = false);

public static class VpnCoexistence
{
    public const string Message = "Обнаружен другой VPN с маршрутами для интернета. Отключите его и повторите подключение либо настройте TARVIS только для выбранных адресов. Чужой VPN автоматически не отключается.";

    public static bool RequiresExclusiveRouting(RoutingOptions options)
    {
        // Application routing currently installs a default route and relays
        // excluded flows itself. It is not an independent subnet-only tunnel.
        if (options.Applications.Mode != "all" || options.Mode != "include" || options.Rules.Length == 0) return true;
        var ranges = new List<(ulong First, ulong Last)>();
        static ulong? Address(string text) => IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            ? ip.GetAddressBytes().Aggregate(0UL, (number, part) => number << 8 | part) : null;
        foreach (string rule in options.Rules)
        {
            var range = rule.Split('-');
            if (range.Length == 2 && Address(range[0]) is { } first && Address(range[1]) is { } last) { ranges.Add((first, last)); continue; }
            var subnet = rule.Split('/');
            if (Address(subnet[0]) is not { } address) continue; // an exact domain resolves to individual hosts
            int prefix = subnet.Length == 1 ? 32 : int.Parse(subnet[1], System.Globalization.CultureInfo.InvariantCulture);
            ulong mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
            ulong network = address & mask;
            ranges.Add((network, network | (uint.MaxValue ^ mask)));
        }
        ulong next = 0;
        foreach (var range in ranges.OrderBy(value => value.First))
        {
            if (range.First > next) return false;
            next = Math.Max(next, range.Last + 1);
            if (next > uint.MaxValue) return true;
        }
        return false;
    }

    // A running process or an installed/down adapter does not mean that a VPN
    // owns traffic. Require an up tunnel AND broad routes on that same adapter.
    public static bool HasOtherFullTunnel(IEnumerable<VpnAdapter> adapters, IReadOnlyList<VpnRoute> routes, uint ownIndex = 0)
        => adapters.Any(adapter => adapter.Up && !adapter.Hardware && !adapter.Owned && adapter.Index != ownIndex &&
            LooksLikeVpn(adapter.Description) && CapturesInternet(routes.Where(route => route.InterfaceIndex == adapter.Index)));

    private static bool LooksLikeVpn(string text) => new[] { "vpn", "wintun", "wireguard", "amnezia", "openvpn", "tap-windows", "tailscale", "nordlynx", "mullvad", "outline", "sstp", "pptp", "l2tp", "ikev2" }
        .Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static bool CapturesInternet(IEnumerable<VpnRoute> routes)
    {
        // Addresses have the same network-order DWORD representation as IP Helper.
        bool lower = false, upper = false;
        foreach (var route in routes)
        {
            if (route.Destination == 0 && route.Mask == 0) return true;
            if (route.Mask != 128) continue;
            lower |= route.Destination == 0;
            upper |= route.Destination == 128;
        }
        return lower && upper;
    }
}

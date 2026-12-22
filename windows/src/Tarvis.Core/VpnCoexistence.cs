using System.Net;
using System.Net.Sockets;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class OtherVpnActiveException() : InvalidOperationException("Another system VPN is active");

// Metric is the combined route/interface metric returned by GetIpForwardTable.
public sealed record VpnRoute(uint InterfaceIndex, uint Destination, uint Mask, uint Metric = 0);
public sealed record VpnAdapter(uint Index, bool Up, bool Hardware, string Description, bool Owned = false)
{
    public bool AccessConnection { get; init; }
    public bool KnownVpn { get; init; }
}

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

    // Compare the broad routes that can actually win on active interfaces.
    // Ignore our routes even after startup, so our preferred default cannot
    // hide another VPN. Equal metrics remain a possible conflict.
    public static bool HasOtherFullTunnel(IEnumerable<VpnAdapter> adapters, IReadOnlyList<VpnRoute> routes, uint ownIndex = 0)
    {
        var active = adapters.Where(adapter => adapter.Up && !adapter.Owned && adapter.Index != ownIndex).ToArray();
        var indexes = active.Select(adapter => adapter.Index).ToHashSet();
        var broad = routes.Where(route => indexes.Contains(route.InterfaceIndex) &&
            (route.Destination == 0 && route.Mask == 0 || route.Mask == 128 && route.Destination is 0 or 128)).ToArray();
        return active.Any(adapter => !adapter.Hardware && !adapter.AccessConnection && (adapter.KnownVpn || NetworkAccessPolicy.LooksLikeVpn(adapter.Description)) &&
            WinsHalf(adapter.Index, 0, broad) && WinsHalf(adapter.Index, 128, broad));
    }

    private static bool WinsHalf(uint index, uint half, IReadOnlyList<VpnRoute> routes)
    {
        // Addresses have the same network-order DWORD representation as IP Helper.
        var candidates = routes.Where(route => route.Mask == 0 || route.Destination == half).ToArray();
        if (candidates.Length == 0) return false;
        uint mask = candidates.Any(route => route.Mask == 128) ? 128U : 0U;
        uint metric = candidates.Where(route => route.Mask == mask).Min(route => route.Metric);
        return candidates.Any(route => route.InterfaceIndex == index && route.Mask == mask && route.Metric == metric);
    }
}

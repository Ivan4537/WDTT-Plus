using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Tarvis.Protocol;

namespace Tarvis.Core;

public interface IVpnDiagnosticNetwork
{
    string DnsConfiguration(uint interfaceIndex);
    Task<IPAddress[]> ResolveAsync(CancellationToken token);
    uint? BestInterface(IPAddress address);
    Task<ProbeResult> HttpsAsync(IReadOnlyList<IPAddress> addresses, CancellationToken token);
}

public static class ConnectionDiagnostics
{
    public const long LifetimeSeconds = 120;

    public static int ReportSlot(ServiceSnapshot? state, int selectedSlot)
    {
        if (selectedSlot is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(selectedSlot));
        return state is { Slot: >= 0 and <= 2 } && state.State is not ("disconnected" or "other_user_active")
            ? state.Slot.Value : selectedSlot;
    }

    public static bool IsForConnection(ServiceSnapshot? state, ProxyCheck? check, long now) =>
        state != null && check != null && state.State is "vpn_ready" or "proxy_ready" &&
        state.Generation == check.Generation && state.TransportEpoch == check.TransportEpoch &&
        check.CheckedAt > 0 && check.CheckedAt <= now + 5;

    public static bool IsCurrent(ServiceSnapshot? state, ProxyCheck? check, long now) =>
        IsForConnection(state, check, now) && check!.CheckedAt >= now - LifetimeSeconds;

    public static bool Successful(IReadOnlyList<ProbeResult> results) => results.Count is > 0 and <= 8 &&
        results.Any(x => x.Protocol is "vpn" or "socks5" or "http" && x.Code == "https_ok") &&
        results.All(x => x.Milliseconds is >= 0 and <= 10000 && (x.Protocol, x.Code) is
            ("vpn" or "socks5" or "http", "https_ok") or ("dns", "dns_ok") or ("dns_config", "dns_config_ok") or ("route", "route_ok") &&
            (x.HttpStatus == null || x.HttpStatus is >= 200 and <= 299));

    public static async Task<IReadOnlyList<ProbeResult>> CheckVpnAsync(
        IVpnDiagnosticNetwork network, uint interfaceIndex, bool split, CancellationToken token)
    {
        if (interfaceIndex is 0 or > 0xffffff) throw new ArgumentOutOfRangeException(nameof(interfaceIndex));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var watch = Stopwatch.StartNew();
        var results = new List<ProbeResult>();
        string stage = "dns_config";
        try
        {
            token.ThrowIfCancellationRequested();
            string configured = network.DnsConfiguration(interfaceIndex);
            results.Add(new(stage, configured, Math.Min(watch.ElapsedMilliseconds, 10_000)));
            if (configured != "dns_config_ok") return FinishUnchanged(results);
            stage = "dns";
            var resolved = await network.ResolveAsync(deadline.Token).WaitAsync(deadline.Token);
            var addresses = resolved.Where(IsPublicIPv4).Distinct().Take(8).ToArray();
            results.Add(new(stage, addresses.Length == 0 ? "dns_failed" : "dns_ok", Math.Min(watch.ElapsedMilliseconds, 10_000)));
            if (addresses.Length == 0) return FinishUnchanged(results);
            stage = "route";
            var routes = addresses.Select(a => (Address: a, Interface: network.BestInterface(a))).ToArray();
            var vpn = routes.Where(x => x.Interface == interfaceIndex).Select(x => x.Address).ToArray();
            string route = routes.Any(x => x.Interface == null || x.Interface == 0) ? "route_unavailable" :
                vpn.Length == routes.Length ? "route_ok" : split ? "route_split" : "route_mismatch";
            results.Add(new(stage, route, Math.Min(watch.ElapsedMilliseconds, 10_000)));
            // Проверка не заменяет маршруты и не пытается открыть сайт физически.
            if (route == "route_unavailable" || !split && route != "route_ok") return FinishUnchanged(results);
            if (vpn.Length == 0)
            {
                results.Add(new("vpn", "target_outside_vpn", 0));
                return results;
            }
            stage = "vpn";
            results.Add(await network.HttpsAsync(vpn, deadline.Token).WaitAsync(deadline.Token));
            return results;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            results.Add(new(stage, "timeout", Math.Min(watch.ElapsedMilliseconds, 10_000)));
            return FinishUnchanged(results);
        }
        catch (Exception error) when (error is SocketException or IOException or HttpRequestException)
        {
            results.Add(new(stage, stage == "dns" ? "dns_failed" : "connection_failed", Math.Min(watch.ElapsedMilliseconds, 10_000)));
            return FinishUnchanged(results);
        }
    }

    private static IReadOnlyList<ProbeResult> FinishUnchanged(List<ProbeResult> results)
    {
        foreach (string stage in new[] { "dns", "route", "vpn" })
            if (!results.Any(x => x.Protocol == stage)) results.Add(new(stage, "not_checked", 0));
        return results;
    }

    private static bool IsPublicIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] is > 0 and < 224 && b[0] is not (10 or 127) &&
            !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && b[1] == 168) && !(b[0] == 100 && b[1] is >= 64 and <= 127);
    }
}

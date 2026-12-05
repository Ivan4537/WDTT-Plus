using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Platform;

public static class VpnDiagnostics
{
    public static Task<IReadOnlyList<ProbeResult>> CheckAsync(uint interfaceIndex, CancellationToken token, bool split = false) =>
        ConnectionDiagnostics.CheckVpnAsync(new Network(interfaceIndex), interfaceIndex, split, token);

    private sealed class Network(uint interfaceIndex) : IVpnDiagnosticNetwork
    {
        public string DnsConfiguration(uint expected)
        {
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    n.OperationalStatus == OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4) &&
                    n.GetIPProperties().GetIPv4Properties()?.Index == expected);
                var servers = nic?.GetIPProperties().DnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(4).ToArray() ?? [];
                if (servers.Length == 0) return "dns_config_missing";
                return servers.All(a => BestInterface(a) == expected) ? "dns_config_ok" : "dns_route_mismatch";
            }
            catch (NetworkInformationException) { return "dns_config_unavailable"; }
        }
        public Task<IPAddress[]> ResolveAsync(CancellationToken token) =>
            Dns.GetHostAddressesAsync(ProxyDiagnostics.TargetUri.Host, AddressFamily.InterNetwork, token);

        public uint? BestInterface(IPAddress address) => GetBestRoute(
            BitConverter.ToUInt32(address.GetAddressBytes()), 0, out var row) == 0 ? row.InterfaceIndex : null;

        public async Task<ProbeResult> HttpsAsync(IReadOnlyList<IPAddress> addresses, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                MaxResponseHeadersLength = 8,
                ConnectCallback = async (context, cancel) =>
                {
                    if (context.DnsEndPoint.Host != ProxyDiagnostics.TargetUri.Host || context.DnsEndPoint.Port != ProxyDiagnostics.TargetUri.Port)
                        throw new IOException("Unexpected diagnostic destination");
                    SocketException? lastFailure = null;
                    foreach (var address in addresses.Take(8))
                    {
                        // Перепроверяем маршрут непосредственно перед отправкой.
                        if (BestInterface(address) != interfaceIndex) continue;
                        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        try
                        {
                            // Не допускает прямой обход при исчезновении VPN-маршрута.
                            // IP_UNICAST_IF = 31 (ws2ipdef.h), индекс в сетевом порядке.
                            socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder((int)interfaceIndex));
                            await socket.ConnectAsync(address, 443, cancel);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch (SocketException error) { socket.Dispose(); lastFailure = error; }
                        catch { socket.Dispose(); throw; }
                    }
                    throw new IOException("VPN diagnostic connection failed", lastFailure);
                }
            };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ProxyDiagnostics.Target);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                return new("vpn", response.IsSuccessStatusCode ? "https_ok" : "http_status", Math.Min(watch.ElapsedMilliseconds, 10_000), (int)response.StatusCode);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or SocketException)
            { return new("vpn", NetworkFailure.Code(error), Math.Min(watch.ElapsedMilliseconds, 10_000)); }
        }
    }
    // MIB_IPFORWARDROW: 14 DWORD; индекс интерфейса расположен по смещению 16.
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct RouteRow { [FieldOffset(16)] public uint InterfaceIndex; }
    [DllImport("iphlpapi.dll")] private static extern uint GetBestRoute(uint destination, uint source, out RouteRow route);
}

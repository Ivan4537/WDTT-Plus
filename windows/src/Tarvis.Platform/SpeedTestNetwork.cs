using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class SpeedTestNetwork
{
    public static SocketsHttpHandler CreateVpnHandler(uint interfaceIndex)
    {
        if (interfaceIndex == 0) throw new ArgumentException("VPN interface required");
        return new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(8), MaxResponseHeadersLength = 8,
            MaxConnectionsPerServer = 4,
            ConnectCallback = async (context, token) =>
            {
                if (context.DnsEndPoint.Host != ConnectionSpeedTest.Host || context.DnsEndPoint.Port != 443) throw new IOException("Unexpected speed test destination");
                var addresses = await Dns.GetHostAddressesAsync(ConnectionSpeedTest.Host, AddressFamily.InterNetwork, token);
                foreach (var address in addresses.Take(8))
                {
                    if (GetBestRoute(BitConverter.ToUInt32(address.GetAddressBytes()), 0, out var route) != 0 || route.InterfaceIndex != interfaceIndex) continue;
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder((int)interfaceIndex));
                        await socket.ConnectAsync(address, 443, token); return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
                throw new IOException("Speed test destination is outside this VPN route");
            }
        };
    }
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct RouteRow { [FieldOffset(16)] public uint InterfaceIndex; }
    [DllImport("iphlpapi.dll")] private static extern uint GetBestRoute(uint destination, uint source, out RouteRow route);
}

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class HotspotInternetCheck
{
    public const string Url = "https://1.0.0.1/cdn-cgi/trace";
    private static readonly Uri Destination = new(Url);
    private static readonly IPAddress Server = IPAddress.Parse(Destination.Host);
    private static readonly Guid Tunnel = new(VpnSharingPolicy.TunnelInterface);

    public static IPAddress? ParseAddress(string text)
    {
        string value = text.Trim();
        if (value.StartsWith("ip=", StringComparison.OrdinalIgnoreCase)) value = value[3..].Trim();
        return IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetwork &&
            address.ToString() == value ? address : null;
    }

    public static async Task<IPAddress> ReadVpnAddressAsync(uint interfaceIndex, CancellationToken token)
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(candidate =>
            candidate.OperationalStatus == OperationalStatus.Up && Guid.TryParse(candidate.Id, out var id) && id == Tunnel);
        var properties = adapter?.GetIPProperties();
        var source = properties?.UnicastAddresses.FirstOrDefault(entry => entry.Address.AddressFamily == AddressFamily.InterNetwork &&
            entry.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)?.Address;
        if (source == null || interfaceIndex == 0 || properties?.GetIPv4Properties()?.Index != interfaceIndex)
            throw new IOException("The TARVIS VPN interface is unavailable.");

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8), MaxResponseHeadersLength = 8,
            ConnectCallback = async (context, cancellation) =>
            {
                if (context.DnsEndPoint.Host != Destination.Host || context.DnsEndPoint.Port != Destination.Port)
                    throw new IOException("Unexpected hotspot check destination.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    // IP_UNICAST_IF pins the outgoing interface even when Windows
                    // prefers another tunnel for unbound host traffic.
                    socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder((int)interfaceIndex));
                    socket.Bind(new IPEndPoint(source, 0));
                    await socket.ConnectAsync(Server, Destination.Port, cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await client.GetAsync(Destination, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
        var buffer = new byte[4097];
        int length = await body.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token);
        if (length < buffer.Length)
        {
            using var trace = new StringReader(Encoding.UTF8.GetString(buffer, 0, length));
            while (trace.ReadLine() is { } line)
                if (line.StartsWith("ip=", StringComparison.Ordinal) && ParseAddress(line) is { } address) return address;
        }
        throw new IOException("The hotspot check did not return an IPv4 address.");
    }
}

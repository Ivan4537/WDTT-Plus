using System.Net;
using System.Net.Sockets;

namespace Tarvis.Core;

public sealed record ProxyNetworkBinding(string InterfaceId, string Name, string Address, string AllowedCidr)
{
    public string Kind { get; init; } = "network";
    public bool HasGateway { get; init; }
    // Presentation only. Transport validation always reads the actual adapter again.
    public string State { get; init; } = "ready";
}
public sealed class ProxyNetworkUnavailableException() : IOException("Selected proxy network unavailable");

public static class ProxyNetworking
{
    public static bool SameBinding(ProxyNetworkBinding? first, ProxyNetworkBinding? second) => first == null ? second == null : second != null &&
        first.InterfaceId == second.InterfaceId && first.Address == second.Address && first.AllowedCidr == second.AllowedCidr;
    public static bool IncludesLan(string access) => access is "lan" or "both";
    public static bool IncludesDevice(string access) => access is "device" or "both";
    public static bool PrivateAddress(string host) => IPAddress.TryParse(host, out var address) && host == address.ToString() && address.AddressFamily == AddressFamily.InterNetwork &&
        address.GetAddressBytes() is var bytes && (bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168);

    public static string RestrictedCidr(string host, int prefixLength)
    {
        if (!PrivateAddress(host) || prefixLength is < 8 or > 30) throw new ArgumentException("Invalid proxy network");
        int prefix = Math.Max(24, prefixLength);
        byte[] bytes = IPAddress.Parse(host).GetAddressBytes();
        uint ip = (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
        uint network = ip & (uint.MaxValue << (32 - prefix));
        return $"{network >> 24}.{network >> 16 & 255}.{network >> 8 & 255}.{network & 255}/{prefix}";
    }

    public static string[] ListenAddresses(string access, int port, ProxyNetworkBinding? lan)
    {
        if (access is not ("device" or "lan" or "both") || port is < 1024 or > 65535) throw new ArgumentException("Invalid proxy access");
        var result = new List<string>();
        if (IncludesDevice(access)) result.Add($"127.0.0.1:{port}");
        if (IncludesLan(access))
        {
            if (lan == null || !PrivateAddress(lan.Address) || !lan.AllowedCidr.Contains('/') ||
                !int.TryParse(lan.AllowedCidr.Split('/')[1], out int prefix) || RestrictedCidr(lan.Address, prefix) != lan.AllowedCidr)
                throw new ProxyNetworkUnavailableException();
            result.Add($"{lan.Address}:{port}");
        }
        return result.ToArray();
    }
}

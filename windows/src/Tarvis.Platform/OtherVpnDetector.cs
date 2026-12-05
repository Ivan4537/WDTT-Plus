using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class OtherVpnDetector
{
    // The same requested GUID is used by system_vpn_windows.go. Never identify
    // our adapter by its user-editable alias or exclude every Wintun adapter.
    private static readonly Guid TarvisAdapter = new("7a93b42e-ae22-42ea-b23c-b46e09c15176");
    public static bool HasActiveFullTunnel(uint ownIndex = 0)
    {
        var adapters = new List<VpnAdapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
            uint index;
            try { index = (uint)(nic.GetIPProperties().GetIPv4Properties()?.Index ?? 0); }
            catch (NetworkInformationException) { continue; } // adapter changed during enumeration
            if (index == 0) continue;
            var info = new MibIfRow2 { InterfaceIndex = index };
            if (GetIfEntry2(ref info) != 0) continue;
            adapters.Add(new(index, true, (info.Flags & 1) != 0, nic.Name + " " + nic.Description,
                Guid.TryParse(nic.Id, out var id) && id == TarvisAdapter));
        }
        return VpnCoexistence.HasOtherFullTunnel(adapters, ReadRoutes().Select(row => row.Route).ToArray(), ownIndex);
    }

    [DllImport("iphlpapi.dll")] private static extern uint GetBestInterface(uint destination, out uint index);

    internal static bool HasMobileDefault(uint index, bool includesHost = false, bool fullHostRouting = true)
    {
        var routes = ReadRoutes();
        var defaults = routes.Where(row => row.Route.Mask == 0 && row.Route.Destination == 0).ToArray();
        bool hotspotDefault = defaults.Any(row => row.Route.InterfaceIndex == index && row.Metric == 60000);
        if (includesHost && fullHostRouting)
            return hotspotDefault &&
                routes.Any(row => row.Route.InterfaceIndex == index && row.Route.Mask == 128 && row.Route.Destination == 0) &&
                routes.Any(row => row.Route.InterfaceIndex == index && row.Route.Mask == 128 && row.Route.Destination == 128) &&
                GetBestInterface(0x09090909, out var lower) == 0 && lower == index &&
                GetBestInterface(0x0101c8d0, out var upper) == 0 && upper == index &&
                HasMobileHostDns(index);
        return hotspotDefault && defaults.Any(row => row.Route.InterfaceIndex != index && row.Metric < 60000) &&
            (!includesHost || HasMobileHostDns(index));
    }

    private static bool HasMobileHostDns(uint index)
    {
        var tunnel = SharingAddress.Find(TarvisAdapter);
        if (tunnel == null) return false;
        try
        {
            var dns = tunnel.GetIPProperties().DnsAddresses.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork).ToArray();
            return dns.Length > 0 && dns.All(ip => HasInterface(ip, index));
        }
        catch (NetworkInformationException) { return false; }
    }

    private static bool HasInterface(IPAddress ip, uint index) =>
        GetBestInterface(BitConverter.ToUInt32(ip.GetAddressBytes()), out var selected) == 0 && selected == index;

    private static List<(VpnRoute Route, uint Metric)> ReadRoutes()
    {
        var routes = new List<(VpnRoute, uint)>();
        // Routing can change during allocation, for example while another VPN
        // connects. Retry ERROR_INSUFFICIENT_BUFFER with a fresh bounded size.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int size = 0;
            uint result = GetIpForwardTable(0, ref size, false);
            if (result != 122 || size < 4 || size > 4 * 1024 * 1024) throw new Win32Exception((int)result);
            nint table = Marshal.AllocHGlobal(size);
            try
            {
                int capacity = size;
                result = GetIpForwardTable(table, ref size, false);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                int count = Marshal.ReadInt32(table);
                if (count < 0 || count > (capacity - 4) / 56) throw new InvalidDataException("Route table size");
                for (int i = 0; i < count; i++)
                {
                    nint row = table + 4 + i * 56;
                    if (Marshal.ReadInt32(row, 20) is not (3 or 4)) continue;
                    routes.Add((new(unchecked((uint)Marshal.ReadInt32(row, 16)), unchecked((uint)Marshal.ReadInt32(row)), unchecked((uint)Marshal.ReadInt32(row, 4))), unchecked((uint)Marshal.ReadInt32(row, 36))));
                }
                return routes;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        throw new Win32Exception(122);
    }
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct MibIfRow2
    {
        [FieldOffset(8)] public uint InterfaceIndex;
        [FieldOffset(1152)] public byte Flags;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetIfEntry2(ref MibIfRow2 row);
    [DllImport("iphlpapi.dll")] private static extern uint GetIpForwardTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool ordered);
}

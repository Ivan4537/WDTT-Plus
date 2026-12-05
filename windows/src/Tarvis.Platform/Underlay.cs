using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Tarvis.Platform;

public sealed record Underlay(uint IPv4Index, uint IPv6Index, string Dns, string Type, string AddressIdentity = "")
{
    public bool SameBinding(Underlay other) => IPv4Index == other.IPv4Index && IPv6Index == other.IPv6Index && Dns == other.Dns;
}

public static class UnderlaySelector
{
    public static Underlay? Select()
    {
        // Read IPv4 defaults without touching routes. Full VPN will retain this
        // physical-table selection even after a TARVIS default has been installed.
        int bytes = 0;
        uint error = GetIpForwardTable(0, ref bytes, false);
        if (error != 122 || bytes < 4 || bytes > 4 * 1024 * 1024) throw new Win32Exception((int)error);
        nint buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            error = GetIpForwardTable(buffer, ref bytes, false);
            if (error != 0) throw new Win32Exception((int)error);
            int count = Marshal.ReadInt32(buffer);
            if (count < 0 || count > (bytes - 4) / 56) throw new InvalidDataException("Route table size");
            var interfaces = NetworkInterface.GetAllNetworkInterfaces().Where(n =>
                n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211).ToArray();
            var candidates = new List<(Underlay Underlay, uint Metric)>();
            for (int i = 0; i < count; i++)
            {
                nint row = buffer + 4 + i * 56;
                if (Marshal.ReadInt32(row) != 0 || Marshal.ReadInt32(row, 4) != 0 || Marshal.ReadInt32(row, 12) == 0) continue;
                uint index = unchecked((uint)Marshal.ReadInt32(row, 16));
                var nic = interfaces.FirstOrDefault(n => IPv4Index(n) == index);
                if (nic == null) continue;
                // Physical hardware capability, not adapter name/product type.
                var info = new MibIfRow2 { InterfaceIndex = index };
                if (GetIfEntry2(ref info) != 0 || (info.InterfaceAndOperStatusFlags & 1) == 0) continue;
                var properties = nic.GetIPProperties();
                string? dns = properties.DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any))?.ToString();
                if (dns == null) continue;
                string addresses = string.Join(',', properties.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString()).Order(StringComparer.Ordinal));
                if (addresses.Length == 0) continue;
                uint v6 = IPv6Index(nic, properties);
                string identity = addresses + ";" + unchecked((uint)Marshal.ReadInt32(row, 12));
                candidates.Add((new(index, v6, dns, nic.NetworkInterfaceType.ToString(), identity), unchecked((uint)Marshal.ReadInt32(row, 36))));
            }
            return candidates.OrderBy(c => c.Metric).ThenBy(c => c.Underlay.IPv4Index).Select(c => c.Underlay).FirstOrDefault();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private static uint IPv4Index(NetworkInterface nic)
    {
        if (!nic.Supports(NetworkInterfaceComponent.IPv4)) return 0;
        try { return (uint)(nic.GetIPProperties().GetIPv4Properties()?.Index ?? 0); }
        // Wintun appears in enumeration before both protocol families exist.
        // A notification for that adapter must not stop the physical underlay.
        catch (NetworkInformationException error) when (error.NativeErrorCode == (int)SocketError.ProtocolNotSupported) { return 0; }
    }
    private static uint IPv6Index(NetworkInterface nic, IPInterfaceProperties properties)
    {
        if (!nic.Supports(NetworkInterfaceComponent.IPv6)) return 0;
        try { return (uint)(properties.GetIPv6Properties()?.Index ?? 0); }
        catch (NetworkInformationException error) when (error.NativeErrorCode == (int)SocketError.ProtocolNotSupported) { return 0; }
    }
    // Native MIB_IF_ROW2 is fixed-size and 8-byte aligned on supported Windows.
    // Only index and hardware-interface flags are needed; preserve exact offsets.
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct MibIfRow2
    {
        [FieldOffset(0)] public ulong InterfaceLuid;
        [FieldOffset(8)] public uint InterfaceIndex;
        [FieldOffset(1152)] public byte InterfaceAndOperStatusFlags;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetIfEntry2(ref MibIfRow2 row);
    [DllImport("iphlpapi.dll")] private static extern uint GetIpForwardTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool ordered);
}

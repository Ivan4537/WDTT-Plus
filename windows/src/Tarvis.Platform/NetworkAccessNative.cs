using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Tarvis.Core;

namespace Tarvis.Platform;

internal static class NetworkAccessNative
{
    internal static readonly Guid OwnAdapter = new("7a93b42e-ae22-42ea-b23c-b46e09c15176");

    internal static IReadOnlyList<NetworkAccessAdapter> Adapters()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var ras = interfaces.Any(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType == NetworkInterfaceType.Ppp)
            ? RasAddresses() : new Dictionary<string, RasAccessKind>(StringComparer.Ordinal);
        var result = new List<NetworkAccessAdapter>();
        foreach (var nic in interfaces)
        {
            try
            {
                var properties = nic.GetIPProperties();
                uint index = nic.Supports(NetworkInterfaceComponent.IPv4) ? (uint)(properties.GetIPv4Properties()?.Index ?? 0) :
                    (uint)(properties.GetIPv6Properties()?.Index ?? 0);
                if (index == 0) continue;
                var native = new InterfaceRow { Index = index };
                bool available = GetIfEntry2(ref native) == 0;
                string[] addresses = properties.UnicastAddresses.Where(value => value.Address.AddressFamily == AddressFamily.InterNetwork &&
                    value.DuplicateAddressDetectionState is not (DuplicateAddressDetectionState.Tentative or DuplicateAddressDetectionState.Duplicate))
                    .Select(value => value.Address.ToString()).Order(StringComparer.Ordinal).ToArray();
                var kinds = addresses.Where(ras.ContainsKey).Select(value => ras[value]).Distinct().ToArray();
                uint v6 = nic.Supports(NetworkInterfaceComponent.IPv6) ? (uint)(properties.GetIPv6Properties()?.Index ?? 0) : 0;
                result.Add(new(index, nic.NetworkInterfaceType.ToString())
                {
                    Up = nic.OperationalStatus == OperationalStatus.Up, MetadataAvailable = available,
                    InterfaceType = available ? native.Type : (uint)nic.NetworkInterfaceType,
                    Hardware = (native.Flags & 1) != 0, Connector = (native.Flags & 4) != 0, Filter = (native.Flags & 2) != 0,
                    TunnelType = native.TunnelType, PhysicalMedium = native.PhysicalMedium, Description = nic.Description,
                    DeviceBus = DeviceBus(nic.Id), Owned = Guid.TryParse(nic.Id, out var guid) && guid == OwnAdapter,
                    Ras = kinds.Contains(RasAccessKind.Vpn) ? RasAccessKind.Vpn : kinds.Length == 1 ? kinds[0] : RasAccessKind.Unknown,
                    IPv6Index = v6, Addresses = addresses,
                    Dns = properties.DnsAddresses.Select(ip => ScopedDns(ip, v6)).ToArray()
                });
            }
            // Interface removal/disable during enumeration must not hide another
            // usable uplink or interrupt the service's network notification pump.
            catch (Exception error) when (error is NetworkInformationException or SocketException) { }
        }
        return result;
    }

    private static string ScopedDns(IPAddress ip, uint index)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal && ip.ScopeId == 0 && index != 0)
            return new IPAddress(ip.GetAddressBytes(), index).ToString();
        return ip.ToString();
    }

    private static string DeviceBus(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return "";
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\" + guid.ToString("B") + @"\Connection");
            string value = key?.GetValue("PnpInstanceID") as string ?? "";
            int slash = value.IndexOf('\\');
            return slash > 0 ? value[..slash].ToUpperInvariant() : "";
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return ""; }
    }

    internal static IReadOnlyList<NetworkAccessRoute> Routes()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int size = 0;
            uint error = GetIpForwardTable(0, ref size, false);
            if (error != 122 || size < 4 || size > 4 * 1024 * 1024) throw new Win32Exception((int)error);
            int capacity = size;
            nint table = Marshal.AllocHGlobal(capacity);
            try
            {
                error = GetIpForwardTable(table, ref size, false);
                if (error == 122) continue;
                if (error != 0) throw new Win32Exception((int)error);
                int count = Marshal.ReadInt32(table);
                if (count < 0 || count > (capacity - 4) / 56) throw new InvalidDataException("Route table size");
                var routes = new List<NetworkAccessRoute>();
                for (int i = 0; i < count; i++)
                {
                    nint row = table + 4 + i * 56;
                    if (Marshal.ReadInt32(row) != 0 || Marshal.ReadInt32(row, 4) != 0 || Marshal.ReadInt32(row, 20) is not (3 or 4)) continue;
                    // PPP/WWAN defaults may be on-link (next hop 0.0.0.0).
                    // This legacy API already includes the interface metric.
                    routes.Add(new(unchecked((uint)Marshal.ReadInt32(row, 16)), unchecked((uint)Marshal.ReadInt32(row, 36)),
                        new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 12))).ToString()));
                }
                return routes;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        throw new Win32Exception(122);
    }

    internal static IReadOnlyList<(uint Higher, uint Lower)> Stack()
    {
        if (GetIfStackTable(out nint table) != 0) return [];
        try
        {
            int count = Marshal.ReadInt32(table);
            if (count < 0 || count > 32768) throw new InvalidDataException("Interface stack size");
            var result = new List<(uint, uint)>();
            for (int i = 0; i < count; i++)
                result.Add((unchecked((uint)Marshal.ReadInt32(table, 4 + i * 8)), unchecked((uint)Marshal.ReadInt32(table, 8 + i * 8))));
            return result;
        }
        finally { FreeMibTable(table); }
    }

    private static Dictionary<string, RasAccessKind> RasAddresses()
    {
        var addresses = new Dictionary<string, RasAccessKind>(StringComparer.Ordinal);
        int stride = Marshal.SizeOf<RasConnection>();
        int bytes = stride;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (bytes < stride || bytes > 1024 * 1024) return addresses;
            int capacity = bytes;
            nint buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                Marshal.WriteInt32(buffer, stride);
                uint error = RasEnumConnectionsW(buffer, ref bytes, out int count);
                if (error == 603) continue;
                if (error != 0 || count < 0 || count > capacity / stride) return addresses;
                for (int i = 0; i < count; i++)
                {
                    var connection = Marshal.PtrToStructure<RasConnection>(buffer + i * stride);
                    var projection = new RasIPv4 { Size = Marshal.SizeOf<RasIPv4>(), Address = "", Server = "" };
                    int size = projection.Size;
                    if (RasGetProjectionInfoW(connection.Handle, 0x8021, ref projection, ref size) != 0 || projection.Error != 0 ||
                        !IPAddress.TryParse(projection.Address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) continue;
                    var kind = connection.DeviceType.ToLowerInvariant() switch
                    {
                        "pppoe" => RasAccessKind.Broadband, "modem" or "isdn" or "serial" => RasAccessKind.Modem,
                        "vpn" => RasAccessKind.Vpn, _ => RasAccessKind.Unknown
                    };
                    string key = ip.ToString();
                    // Ambiguous address ownership must never authorize a VPN as
                    // a modem connection. RAS names/phone numbers are not logged.
                    if (addresses.TryGetValue(key, out var old) && old != kind) kind = RasAccessKind.Vpn;
                    addresses[key] = kind;
                }
                return addresses;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return addresses;
    }

    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct InterfaceRow
    {
        [FieldOffset(8)] public uint Index;
        [FieldOffset(1128)] public uint Type;
        [FieldOffset(1132)] public uint TunnelType;
        [FieldOffset(1140)] public uint PhysicalMedium;
        [FieldOffset(1152)] public byte Flags;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RasConnection
    {
        public int Size;
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Entry;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string DeviceType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Phonebook;
        public uint SubEntry;
        public Guid EntryGuid;
        public uint Flags;
        public long LogonLuid;
        public Guid CorrelationGuid;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RasIPv4
    {
        public int Size;
        public uint Error;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string Address;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string Server;
        public uint Options, ServerOptions;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetIfEntry2(ref InterfaceRow row);
    [DllImport("iphlpapi.dll")] private static extern uint GetIpForwardTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sorted);
    [DllImport("iphlpapi.dll")] private static extern uint GetIfStackTable(out nint table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(nint table);
    [DllImport("rasapi32.dll", ExactSpelling = true)] private static extern uint RasEnumConnectionsW(nint connections, ref int size, out int count);
    [DllImport("rasapi32.dll", ExactSpelling = true)] private static extern uint RasGetProjectionInfoW(nint connection, uint projection, ref RasIPv4 value, ref int size);
}

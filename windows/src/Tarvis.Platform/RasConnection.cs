using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Platform;

// Windows ras.h packs RASCONNW on 4-byte boundaries even on x64 and ARM64.
// Natural pointer alignment makes RasEnumConnectionsW reject dwSize (error 632).
[StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
internal struct RasConnection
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

    public readonly RasAccessKind Kind => DeviceType.ToLowerInvariant() switch
    {
        "pppoe" => RasAccessKind.Broadband,
        "modem" or "isdn" or "serial" => RasAccessKind.Modem,
        "vpn" => RasAccessKind.Vpn,
        _ => RasAccessKind.Unknown
    };
}

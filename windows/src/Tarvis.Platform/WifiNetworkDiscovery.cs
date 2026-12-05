using System.Runtime.InteropServices;
using System.Text;
using Tarvis.Core;

namespace Tarvis.Platform;

public sealed class WifiNetworkDiscovery
{
    public IReadOnlyList<string> Ssids { get; private init; } = [];
    public string Code { get; private init; } = "unavailable";
    public override string ToString() => "WifiNetworkDiscovery [protected]";

    // Read Windows' existing WLAN list only on an explicit click. No active
    // scan, Wi-Fi keys, BSSID collection or location permission request.
    public static WifiNetworkDiscovery Read()
    {
        nint handle = 0, interfaces = 0;
        try
        {
            uint error = WlanOpenHandle(2, 0, out _, out handle);
            if (error != 0) return new() { Code = error == 5 ? "permission" : "unavailable" };
            error = WlanEnumInterfaces(handle, 0, out interfaces);
            if (error != 0) return new() { Code = error == 5 ? "permission" : "unavailable" };
            int count = Marshal.ReadInt32(interfaces);
            if (count is < 0 or > 64) return new();
            if (count == 0) return new() { Code = "no_adapter" };
            var names = new HashSet<string>(StringComparer.Ordinal); bool denied = false;
            for (int i = 0; i < count; i++)
            {
                // WLAN_INTERFACE_INFO: GUID, WCHAR[256], WLAN_INTERFACE_STATE.
                var id = Marshal.PtrToStructure<Guid>(interfaces + 8 + i * 532);
                error = WlanGetAvailableNetworkList(handle, ref id, 0, 0, out nint list);
                try
                {
                    if (error != 0) { denied |= error == 5; continue; }
                    int networks = Marshal.ReadInt32(list);
                    if (networks is < 0 or > 4096) continue;
                    for (int n = 0; n < networks; n++)
                    {
                        // WLAN_AVAILABLE_NETWORK: profile name precedes DOT11_SSID.
                        nint entry = list + 8 + n * 628;
                        int length = Marshal.ReadInt32(entry, 512);
                        if (length is < 1 or > 32) continue;
                        byte[] bytes = new byte[length]; Marshal.Copy(entry + 516, bytes, 0, length);
                        string ssid;
                        try { ssid = new UTF8Encoding(false, true).GetString(bytes); }
                        catch (DecoderFallbackException) { continue; }
                        if (TrustedNetworks.ValidSsid(ssid)) names.Add(ssid);
                    }
                }
                finally { if (list != 0) WlanFreeMemory(list); }
            }
            return new() { Ssids = names.Order(StringComparer.CurrentCulture).ToArray(), Code = names.Count > 0 ? "ok" : denied ? "permission" : "empty" };
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or TypeLoadException or PlatformNotSupportedException)
        { return new(); }
        finally
        {
            if (interfaces != 0) WlanFreeMemory(interfaces);
            if (handle != 0) WlanCloseHandle(handle, 0);
        }
    }
    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, nint reserved, out uint negotiatedVersion, out nint handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(nint handle, ref Guid id, uint flags, nint reserved, out nint list);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(nint memory);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(nint handle, nint reserved);
}

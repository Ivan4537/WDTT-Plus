using System.Runtime.InteropServices;
using System.ServiceProcess;
using Tarvis.Core;

namespace Tarvis.Platform;

// Read-only diagnostics after a failed start. Never used as a startup gate:
// a successful tethering operation does not depend on WLAN enumeration.
public static class MobileHotspotFailure
{
    public static async Task<string> CodeAsync(Exception error)
    {
        string code = error switch
        {
            VpnSharingException sharing => sharing.Code,
            MobileHotspotException { Code.Length: > 0 } hotspot => hotspot.Code,
            _ => "sharing_mobile_failed"
        };
        if (!HotspotFailure.MayRefine(code) || error is not (COMException or MobileHotspotException or System.ComponentModel.Win32Exception)) return code;
        try
        {
            // Native WLAN queries have no cancellation API. Bound how long the
            // caller waits; the worker only reads and closes its own handle.
            return await Task.Run(async () =>
            {
                var first = ReadAvailability();
                if (first is not (WifiAvailability.Unavailable or WifiAvailability.ServiceStopped)) return code;
                await Task.Delay(250);
                return HotspotFailure.Refine(code, first, ReadAvailability());
            }).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception failure) when (failure is System.TimeoutException or System.ComponentModel.Win32Exception or
            InvalidOperationException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or
            PlatformNotSupportedException or System.Security.SecurityException)
        { return code; }
    }

    private static WifiAvailability ReadAvailability()
    {
        using var service = new ServiceController("WlanSvc");
        if (service.Status == ServiceControllerStatus.Stopped) return WifiAvailability.ServiceStopped;
        if (service.Status != ServiceControllerStatus.Running) return WifiAvailability.Unknown;
        uint status = WlanOpenHandle(2, 0, out _, out var handle);
        if (status != 0 || handle == 0) return WifiAvailability.Unknown;
        try
        {
            status = WlanEnumInterfaces(handle, 0, out var list);
            if (status != 0 || list == 0) return WifiAvailability.Unknown;
            try
            {
                // WLAN_INTERFACE_INFO_LIST starts with the DWORD item count.
                // Only enabled WLAN interfaces are enumerated: do not claim
                // physical absence, or inspect stale Wi-Fi Direct adapters.
                int count = Marshal.ReadInt32(list);
                return count == 0 ? WifiAvailability.Unavailable : count is > 0 and <= 1024 ? WifiAvailability.Available : WifiAvailability.Unknown;
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(handle, 0); }
    }

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanOpenHandle(uint version, nint reserved, out uint negotiatedVersion, out nint handle);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanCloseHandle(nint handle, nint reserved);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern void WlanFreeMemory(nint memory);
}

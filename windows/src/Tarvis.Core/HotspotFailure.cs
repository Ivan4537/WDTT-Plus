namespace Tarvis.Core;

public enum WifiAvailability { Unknown, Available, Unavailable, ServiceStopped }

public static class HotspotFailure
{
    public static string CapabilityCode(string capability) => capability switch
    {
        "DisabledByHardwareLimitation" => "sharing_hotspot_hardware",
        "DisabledByGroupPolicy" => "sharing_hotspot_policy",
        _ => ""
    };

    public static string OperationCode(string status) => status == "WiFiDeviceOff" ? "sharing_wifi_off" : "";

    // Only refine an otherwise unexplained startup failure. A read failure,
    // changing hardware or another known cause never proves missing Wi-Fi.
    public static bool MayRefine(string code) => code is "sharing_mobile_failed" or "sharing_hotspot_hardware";
    public static string Refine(string code, WifiAvailability first, WifiAvailability second) => !MayRefine(code) ? code : (first, second) switch
    {
        (WifiAvailability.Unavailable, WifiAvailability.Unavailable) => "sharing_wifi_unavailable",
        (WifiAvailability.ServiceStopped, WifiAvailability.ServiceStopped) => "sharing_wifi_service_stopped",
        _ => code
    };
}

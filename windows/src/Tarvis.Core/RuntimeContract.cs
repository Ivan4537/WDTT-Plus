namespace Tarvis.Core;

public static class RuntimeContract
{
    public const string Prefix = "WDTT_RUNTIME_V1|";
    public static string Version { get; } = typeof(RuntimeContract).Assembly.GetName().Version!.Major.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool IsCompatible(string line, bool requireVpn = false, bool requireRouting = false, bool requireApplications = false, bool requireCombinedRouting = false, bool requireProxyLan = false, bool requireSharing = false, bool requireMobileHotspot = false, bool requireMobileHostVpn = false, bool requireMobileHostRules = false)
    {
        string[] parts = line.Split('|');
        bool host = parts.Length == 13 && parts[12] is "mobile_host=1" or "mobile_host=2" or "mobile_host=3" or "mobile_host=4";
        if (requireMobileHostVpn && (!host || parts[12] is not ("mobile_host=3" or "mobile_host=4"))) return false;
        if (requireMobileHostRules && (!host || parts[12] != "mobile_host=4")) return false;
        if (host) parts = parts[..12];
        bool mobile = parts.Length == 12 && parts[11] == "mobile=1";
        if (requireMobileHotspot && !mobile) return false;
        if (mobile) parts = parts[..11];
        bool sharing = parts.Length == 11 && parts[10] == "sharing=1";
        if (requireSharing && !sharing) return false;
        if (sharing) parts = parts[..10];
        bool lan = parts.Length == 10 && parts[9] == "lan=1";
        if (requireProxyLan && !lan) return false;
        if (lan) parts = parts[..9];
        string expected = Version;
        if (requireApplications && (parts.Length != 9 || parts[8] is not ("apps=1" or "apps=2"))) return false;
        if (requireCombinedRouting && (parts.Length != 9 || parts[8] != "apps=2")) return false;
        return (parts.Length == 5 && !requireVpn && !requireRouting || parts.Length == 6 && parts[5] == "vpn=1" && !requireRouting ||
            parts.Length is 8 or 9 && parts[5] == "vpn=1" && parts[6] == "routing=1" && parts[7] == "captcha=1" && (parts.Length == 8 || parts[8] is "apps=1" or "apps=2")) && parts[0] == "WDTT_RUNTIME_V1" && parts[1] == expected &&
            parts[2].Length is > 0 and <= 64 && parts[2].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
            parts[3] == "startup=1" && parts[4] == "proxy=1";
    }
}

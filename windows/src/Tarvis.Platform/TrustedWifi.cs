using System.Net.NetworkInformation;
using Windows.Networking.Connectivity;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class TrustedWifi
{
    // GetConnectedSsid не запрашивает BSSID, сканирование или геолокацию.
    // Сопоставляем только физический интерфейс, выбранный для TARVIS, а не
    // любую подключённую Wi-Fi сеть рядом с активным Ethernet.
    public static string? ReadSsid(Underlay? underlay)
    {
        if (underlay?.Type != "Wireless80211" || underlay.IPv4Index == 0) return null;
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up &&
                n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties()?.Index == underlay.IPv4Index);
            if (nic == null || !Guid.TryParse(nic.Id, out var id)) return null;
            var profiles = NetworkInformation.GetConnectionProfiles().Where(p => p.IsWlanConnectionProfile &&
                p.NetworkAdapter?.NetworkAdapterId == id && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None).ToArray();
            if (profiles.Length != 1) return null;
            string? ssid = profiles[0].WlanConnectionProfileDetails?.GetConnectedSsid();
            return TrustedNetworks.ValidSsid(ssid) ? ssid : null;
        }
        // Неизвестная сеть всегда защищается VPN. Ошибки ОС не содержат SSID в журнале.
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or
            NetworkInformationException or InvalidOperationException or NotSupportedException or TypeLoadException or DllNotFoundException)
        { return null; }
    }
}

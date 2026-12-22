using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record TeamsStartup(string Store, string Key, bool RetryPending)
{ public override string ToString() => "TeamsStartup [protected]"; }

public static class TransportStart
{
    public static IReadOnlyList<string> Arguments(StartRequest value, uint interfaceV4, uint interfaceV6, string dns, bool checkHashes = false, ProxyNetworkBinding? proxyNetwork = null)
    {
        StartValidation.Validate(value, checkHashes);
        if (interfaceV4 is 0 or > 0xffffff || interfaceV6 > 0xffffff || !NetworkAccessPolicy.UsableDns(dns) ||
            System.Net.IPAddress.Parse(dns).AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && interfaceV6 == 0)
            throw new ArgumentException("Invalid underlay");
        string[] addresses = ProxyNetworking.ListenAddresses(checkHashes || value.Mode == "vpn" ? "device" : value.Options.ProxyAccess, value.ProxyPort, proxyNetwork);
        bool proxyAuth = !checkHashes && value.Mode != "vpn" && value.Options.ProxyAuthentication;
        return ["-startup-config-stdin", "-peer", $"{value.Connection.Host}:{value.Connection.DtlsPort}",
            "-listen", $"127.0.0.1:{value.Connection.LocalPort}", "-n", value.Workers.ToString(),
            "-device-id", value.DeviceId, "-device-info", WindowsDeviceMetadata.Create(),
            "-transport-session", Guid.NewGuid().ToString("N"), "-mode", value.Mode,
            "-proxy-listen", addresses[0], "-socks-listen", addresses[0], "-http-listen", addresses[0],
            "-proxy-extra-listen", addresses.Length > 1 ? addresses[1] : "", "-proxy-allow-cidr", addresses.Any(address => !address.StartsWith("127.0.0.1:", StringComparison.Ordinal)) ? proxyNetwork!.AllowedCidr : "",
            "-turn-stream-first=" + value.StreamOnly.ToString().ToLowerInvariant(), "-turn-sni", value.Sni,
            "-hash-fallback=" + Flag(!value.VkTeams && value.Options.HashFallback), "-config-first-start=" + Flag(value.Options.ConfigFirstStart),
            "-transport-experiment", value.Options.Experiment, "-fingerprint", value.Options.Fingerprint,
            "-socks-udp=" + Flag(value.Options.ProxyUdp), "-proxy-auth=" + Flag(proxyAuth),
            "-socks-auth=" + Flag(proxyAuth), "-http-auth=" + Flag(proxyAuth),
            "-check-hashes=" + Flag(checkHashes),
            "-vk-teams=" + Flag(value.VkTeams),
            "-vk-authorized=" + Flag(value.VkAuthorized),
            "-vkcalls-preflight=" + Flag(!value.VkTeams && !value.VkAuthorized && value.Options.VkCallsPreflight),
            "-captcha-mode", value.Options.CaptchaMode,
            "-underlay-v4", interfaceV4.ToString(), "-underlay-v6", interfaceV6.ToString(), "-underlay-dns", dns];
    }

    public static string StartupLine(StartRequest value, bool checkHashes = false, TeamsStartup? teams = null)
    {
        StartValidation.Validate(value, checkHashes);
        if (value.VkTeams && teams == null) throw new ArgumentException("Guest store required");
        var routing = RoutingRules.Active(value.Routing);
        bool proxyAuth = !checkHashes && value.Mode != "vpn" && value.Options.ProxyAuthentication;
        Dictionary<string, object>? vpnRouting = null;
        if (value.Mode == "vpn" && !checkHashes)
        {
            bool mobile = VpnSharingPolicy.Mobile(value);
            vpnRouting = new()
            {
                ["mode"] = routing.Mode, ["rules"] = routing.Rules, ["dns"] = routing.Dns,
                ["applications"] = new { mode = routing.Applications.Mode, paths = routing.Applications.Paths },
                ["sharing_interface"] = value.Options.VpnSharing && !mobile ? value.Options.VpnSharingInterface : ""
            };
            if (mobile)
            {
                vpnRouting["mobile_hotspot"] = true;
                if (value.Options.MobileUseHostVpn) vpnRouting["mobile_host_vpn"] = true;
            }
        }
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            vk_hashes = value.VkTeams ? "" : VkHashes.Normalize(value.Connection.Hashes),
            teams_store = teams?.Store ?? "", teams_key = teams?.Key ?? "", teams_retry_pending = teams?.RetryPending ?? false, connection_password = value.Connection.Password,
            custom_vk_client_id = "", custom_vk_client_secret = "",
            socks_username = proxyAuth ? value.Options.ProxyUsername : "",
            socks_password = proxyAuth ? value.Options.ProxyPassword : "",
            routing = vpnRouting
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (payload.Length > 32 * 1024) { System.Security.Cryptography.CryptographicOperations.ZeroMemory(payload); throw new ArgumentException("Startup configuration too large"); }
        try { return "START_CONFIG|" + Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(payload); }
    }
    private static string Flag(bool value) => value ? "true" : "false";
}

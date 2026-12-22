using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record ConnectionCorrection(string Label, string Section, string Field = "");

public static class ConnectionCorrections
{
    public static ConnectionCorrection? Profile(string code, bool managed) => code switch
    {
        "managed_access" or "managed_update" => new("Открыть доступ и хеши", managed ? "Доступ и хеши" : "Параметры профиля"),
        "profile_hashes" => new("Настроить VK-хеши", managed ? "Доступ и хеши" : "Параметры профиля", managed ? "managedHashes" : "hashes"),
        "profile_host" => new("Указать адрес сервера", "Параметры профиля", "host"),
        "profile_password" => new("Проверить пароль", "Параметры профиля", "password"),
        "profile_ports" => new("Проверить порты", "Параметры профиля", "dtls"),
        "profile_workers" => new("Настроить потоки", "Параметры профиля", "workers"),
        "profile_mode" => new("Выбрать режим", "Параметры профиля", "mode"),
        "profile_transport" => new("Настроить транспорт", "Параметры профиля", "sni"),
        "profile_proxy" => new("Настроить прокси", "Параметры профиля", "proxySettings"),
        "profile_dns" => new("Исправить DNS", "Правила VPN", "routingDns"),
        "profile_rules" => new("Исправить правила VPN", "Правила VPN", "routingRules"),
        "profile_routing" => new("Проверить DNS и правила", "Правила VPN", "routingDns"),
        "profile_trusted_networks" => new("Проверить доверенные сети", "Доверенные сети", "trustedSsids"),
        "service_unavailable" => new("Открыть настройки", "Настройки"),
        "probe_not_ready" => new("Перейти к подключению", "Подключение"),
        "hash_check_busy" => new("Перейти к подключению", "Подключение"),
        "server_access" => new("Настроить SSH-доступ", "SSH-доступ"),
        "sharing_full_routing_required" => new("Открыть правила VPN", "Правила VPN"),
        "sharing_hotspot_running" or "sharing_hotspot_busy" => new("Параметры хот-спота", "windows_hotspot"),
        "sharing_wifi_off" or "sharing_hotspot_policy" => new("Параметры хот-спота", "windows_hotspot"),
        "sharing_wifi_unavailable" or "sharing_wifi_service_stopped" or "sharing_hotspot_hardware" => new("Параметры сети Windows", "windows_connections"),
        "sharing_windows_in_use" => new("Параметры сети Windows", "windows_connections"),
        "sharing_network_required" or "sharing_network_unavailable" or "sharing_downstream_required" or "sharing_windows_other_network" => new("Настроить раздачу VPN", "Параметры профиля", "sharingNetwork"),
        _ when code.StartsWith("sharing_", StringComparison.Ordinal) => new("Открыть раздачу VPN", "Подключение", "sharingStatus"),
        "import_link" => new("Исправить ссылку", "Импорт и экспорт", "import"),
        _ => null
    };

    public static ConnectionCorrection Runtime(string code, ServiceSnapshot? state, ProxyCheck? check, bool managed)
    {
        if (code.StartsWith("routing_", StringComparison.Ordinal) || RoutingDiagnostics.FailureCode(state).Length > 0)
            return new("Открыть правила VPN", "Правила VPN", "routingRules");
        if (TeamsDiagnostics.Current(state) != null || code.StartsWith("vk_teams_", StringComparison.Ordinal))
            return new("Открыть режим ВК", "Параметры профиля", "vkMode");
        if (code.StartsWith("vk_account_", StringComparison.Ordinal) && VkConnectionIssue.Known(code[11..]) ||
            VkConnectionIssue.FromSnapshot(state).Length > 0)
            return new("Открыть режим ВК", "Параметры профиля", "vkMode");
        if (code is "ok" or "error" && state?.State == "error" && state.Logs.LastOrDefault(value => value.Level is "error" or "warning")?.Code is { } failure && VpnSharingPolicy.KnownCode(failure))
            code = failure;
        if (code.StartsWith("sharing_", StringComparison.Ordinal)) return Profile(code, managed)!;
        if (state?.Sharing is { Code.Length: > 0 }) return new("Открыть раздачу VPN", "Подключение", "sharingStatus");
        if (state?.State == "error" && state.Logs.LastOrDefault(value => value.Level == "error")?.Code is "proxy_firewall" or "proxy_firewall_policy")
            return new("Проверить брандмауэр", "proxy_firewall");
        if (code == "other_vpn_active" || state?.State == "vpn_conflict") return new("Открыть правила VPN", "Правила VPN");
        if (state?.PendingCaptchas > 0) return new("Открыть CAPTCHA", "captcha");
        if (state?.State == "user_interaction_required") return new("Открыть подключение", "Подключение");
        if (state?.HashChecks is { Count: > 0 } hashes && hashes.All(x => x.State is "dead" or "auth_required" or "blocked" or "full"))
            return Profile("profile_hashes", managed)!;
        if (check?.Results.Any(x => x.Code is "dns_failed" or "dns_config_missing" or "dns_route_mismatch" or "route_mismatch" or "route_unavailable") == true)
            return Profile("profile_routing", managed)!;
        return code switch
        {
            "proxy_network_unavailable" => new("Настроить прокси", "Параметры профиля", "mode"),
            "proxy_firewall" or "proxy_firewall_policy" => new("Проверить брандмауэр", "proxy_firewall"),
            "hash_check_busy" => Profile("hash_check_busy", managed)!,
            "invalid_request" => new("Проверить параметры", "Параметры профиля"),
            "ipc_version_mismatch" => new("Открыть обновления", "Настройки"),
            _ => new("Открыть журнал", "Журнал")
        };
    }
}

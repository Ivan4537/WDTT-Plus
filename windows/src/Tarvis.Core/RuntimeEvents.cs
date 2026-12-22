using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record RuntimeEvent(string Kind, string Message, string Level = "info", int Index = 0, string Value = "", WorkerTelemetry? Telemetry = null, RuntimePathSample? Paths = null, TrafficCounters? Traffic = null);

// Разбираются только целые известные события. Исходный текст никогда не становится журналом.
public static class RuntimeEvents
{
    private static readonly Regex Proxy = new(@"\APROXY_READY\|(auto|socks5|http)\|([0-9.,:]{7,64})\|udp=(true|false)\|auth=(true|false)\z");
    private static readonly Regex Hash = new(@"\AHASH_CHECK_V1\|([1-4])\|(ok|auth_required|access_required|captcha|dead|blocked|full|limited|network|error)\z");
    private static readonly Regex BeginHash = new(@"\AHASH_CHECK_START_V1\|([1-4])\z");
    private static readonly Regex Path = new(@"\A\[CONNECTION\] (READY [0-9]+|TRY) (udp|tcp|tls|tls-front|h2|h3)\z");
    private static readonly Regex Pause = new(@"\A\[CONNECTION\] PAUSED [0-9]+ [0-9]+\z");
    private static readonly Regex Retry = new(@"\A\[CONNECTION\] RETRYING [0-9]+\z");
    private static readonly Regex Telemetry = new(@"\ARUNTIME_STATUS_V1\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,2})\|(0|[1-9][0-9]{0,2})\|(0|[1-9][0-9]{0,2})\|(unknown|conflict|[1-9][0-9]{0,3})\z");
    public static RuntimeEvent? Parse(string line, StartRequest active, bool checking, ProxyNetworkBinding? proxyNetwork = null)
    {
        if (line.Length > 4096 || line.Any(char.IsControl)) return null;
        if (!checking && RoutingDiagnostics.Parse(line, active) is { } routing) return routing;
        if (active.VkTeams && !checking)
        {
            if (TeamsDiagnostics.Parse(line) is { } issue) return new("teams_issue", TeamsDiagnostics.Log(issue), "warning", issue.Group, issue.Code);
            if (TeamsDiagnostics.Ready(line) is { } group) return new("teams_ready", "", Index: group);
        }
        if (!checking && line.StartsWith("SERVER_REJECTED_V1|", StringComparison.Ordinal) &&
            ServerAccessFailure.Message(line["SERVER_REJECTED_V1|".Length..]) is { } rejection)
            return new("error", rejection, "error", Value: "server_" + line["SERVER_REJECTED_V1|".Length..]);
        if (!active.VkTeams && line.StartsWith("VK_ACCOUNT_V1|", StringComparison.Ordinal))
        {
            string code = line[14..];
            if (VkConnectionIssue.Known(code))
                return new("vk_issue", VkConnectionIssue.Message(code), "warning", Value: code);
            return null;
        }
        if (!checking && TrafficCounters.Parse(line) is { } traffic) return new("traffic_counters", "", Traffic: traffic);
        if (!checking && line.StartsWith("TRAFFIC_STATUS_V1|", StringComparison.Ordinal))
        {
            string status = line[18..];
            if (TrafficAvailability.Message(status) is { } message) return new("traffic_status", message, status == "available" ? "info" : "warning", Value: status);
            return null;
        }
        var sample = Telemetry.Match(line);
        if (sample.Success && !checking && long.TryParse(sample.Groups[1].Value, out long sequence) &&
            long.TryParse(sample.Groups[2].Value, out long sampledAt))
        {
            string version = sample.Groups[6].Value;
            var telemetry = new WorkerTelemetry(sequence, sampledAt, int.Parse(sample.Groups[3].Value), int.Parse(sample.Groups[4].Value),
                int.Parse(sample.Groups[5].Value), int.TryParse(version, out int number) ? number : null,
                version is "unknown" or "conflict" ? version : "reported");
            return RuntimeTelemetryTracker.Valid(telemetry) && telemetry.Requested == active.Workers
                ? new("telemetry", "", Telemetry: telemetry) : null;
        }
        if (!checking && RuntimePathSample.Parse(line, active.Workers) is { } paths)
            return new("paths", "", Paths: paths);
        if (!checking && active.Mode == "vpn")
        {
            if (VpnSharingPolicy.Mobile(active) && active.Options.MobileUseHostVpn &&
                Regex.Match(line, @"\AMOBILE_TUN_V1\|([1-9][0-9]{0,7})\z") is { Success: true } tun &&
                int.TryParse(tun.Groups[1].Value, out int prepared) && prepared <= 0xffffff)
                return new("mobile_tunnel", "DNS ответил через туннель. Подготавливаем хот-спот.", Index: prepared);
            var vpn = Regex.Match(line, @"\AVPN_READY_V1\|([1-9][0-9]{0,7})\|ipv4\|dns=1\|firewall=1\|ipv6=blocked\z");
            if (vpn.Success && int.TryParse(vpn.Groups[1].Value, out int index) && index <= 0xffffff)
                return new("vpn_ready", RoutingPresentation.ApplicationsActive(active.Routing)
                    ? "VPN IPv4 готов; правила приложений и адресов применены, системный DNS защищён, IPv6 заблокирован"
                    : active.Routing.Mode == "all" || active.Routing.Rules.Length == 0
                    ? "VPN IPv4 готов; DNS настроен, обход туннеля и IPv6 заблокированы"
                    : "Раздельный VPN IPv4 готов; DNS и выбранные адреса защищены, IPv6 заблокирован", Index: index);
        }
        var match = Proxy.Match(line);
        if (match.Success && !checking && match.Groups[1].Value == active.Mode &&
            (!ProxyNetworking.IncludesLan(active.Options.ProxyAccess) || proxyNetwork != null) &&
            match.Groups[2].Value == string.Join(',', ProxyNetworking.ListenAddresses(active.Options.ProxyAccess, active.ProxyPort, proxyNetwork)) &&
            (match.Groups[3].Value == "true") == (active.Options.ProxyUdp || active.Mode == "auto") &&
            (match.Groups[4].Value == "true") == active.Options.ProxyAuthentication)
            return new("proxy_ready", ProxyNetworking.IncludesLan(active.Options.ProxyAccess) ? "Сетевой прокси готов; HTTPS ещё не проверен" : "Локальный прокси готов; HTTPS ещё не проверен");
        if (checking)
        {
            match = Hash.Match(line);
            if (match.Success) return new("hash", "Результат проверки VK-хеша", Index: int.Parse(match.Groups[1].Value), Value: match.Groups[2].Value);
            match = BeginHash.Match(line);
            if (match.Success) return new("hash", "Проверка VK-хеша", Index: int.Parse(match.Groups[1].Value), Value: "checking");
        }
        if (!active.VkTeams && line == "USER_INTERACTION_REQUIRED_V1|captcha") return new("interaction", "Для проверки VK требуется действие пользователя", "warning");
        if (line == "VPN_ERROR_V1|host_route")
            return new("error", VpnSharingPolicy.Message("sharing_host_route"), "error");
        if (line is "VPN_ERROR_V1|tunnel_dns" or "VPN_ERROR_V1|host_dns")
            return new("error", VpnSharingPolicy.Message(line.EndsWith("|host_dns", StringComparison.Ordinal) ? "sharing_host_dns" : "sharing_tunnel_dns"), "error");
        if (Regex.IsMatch(line, @"\AVPN_ERROR_V1\|(configuration|routing_dns|driver|adapter|firewall|wireguard|interface|address|dns|route|applications)\z"))
        {
            string step = line.Split('|')[1] switch
            {
                "configuration" => "конфигурация сервера",
                "routing_dns" => "DNS доменных правил (проверьте список в «Правилах VPN»)",
                "driver" => "проверка DLL Wintun",
                "adapter" => "создание адаптера Wintun",
                "firewall" => "сетевая защита (проверьте SID службы)",
                "applications" => "маршрутизация приложений (проверьте правила .exe)",
                "wireguard" => "запуск WireGuard",
                "interface" => "параметры интерфейса",
                "address" => "адрес адаптера",
                "dns" => "DNS",
                _ => "маршрут IPv4"
            };
            return new("error", "Ошибка настройки VPN: " + step, "error");
        }
        if (line == "VPN_ERROR|runtime") return new("error", "Не удалось настроить VPN: проверьте драйвер, права службы и сетевую конфигурацию", "error");
        if (line == "RUNTIME_ERROR_V1|underlay") return new("error", "Не удалось использовать выбранное подключение к провайдеру. Проверьте состояние интерфейса и отчёт подключения.", "error", Value: "network");
        if (line == "RUNTIME_ERROR_V1|server_dns") return new("error", "Не удалось определить IP-адрес сервера. Проверьте DNS и доступ к сети.", "error", Value: "network");
        if (line == "RUNTIME_ERROR_V1|server_address") return new("error", "Некорректный адрес сервера. Проверьте параметры профиля.", "error");
        if (line == "RUNTIME_ERROR_V1|transport_socket") return new("error", "Windows отклонила сетевой сокет подключения. Проверьте сетевые ограничения.", "error", Value: "network");
        if (line == "RUNTIME_ERROR_V1|proxy_port") return new("error", $"Порт локального прокси {active.ProxyPort} занят. Освободите его или выберите другой порт в параметрах профиля.", "error");
        if (line == "PROXY_ERROR|runtime") return new("error", "Не удалось запустить локальный прокси. Проверьте его параметры и журнал.", "error");
        match = Path.Match(line);
        if (match.Success) return match.Groups[1].Value == "TRY"
            ? new("path_try", "Проверка пути подключения", Value: match.Groups[2].Value)
            : new("path_ready", "Рабочий канал подтверждён", Value: match.Groups[2].Value);
        if (Pause.IsMatch(line)) return new("path_paused", "Повтор подключения отложен", "warning");
        if (Retry.IsMatch(line)) return new("path_try", "Возобновление подключения после паузы");
        return null;
    }
}

public sealed class HashCheckProgress
{
    private readonly Dictionary<int, string> values = [];
    public void Reset(int count)
    {
        if (count is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(count));
        values.Clear(); for (int i = 1; i <= count; i++) values[i] = "pending";
    }
    public bool Apply(RuntimeEvent item)
    {
        if (item.Kind != "hash" || !values.TryGetValue(item.Index, out var current) || current is not ("pending" or "checking")) return false;
        values[item.Index] = item.Value; return true;
    }
    public void Interrupt(string code)
    {
        foreach (int index in values.Keys.ToArray())
            if (values[index] is "pending" or "checking") values[index] = values[index] == "checking" && code == "captcha" ? "captcha" : "cancelled";
    }
    public bool Complete => values.Count > 0 && values.Values.All(x => x is not ("pending" or "checking" or "cancelled"));
    public IReadOnlyList<HashCheck> Snapshot() => values.Select(p => new HashCheck(p.Key, p.Value)).ToArray();
}

public static class TrafficAvailability
{
    public static string Title(string value) => value switch
    {
        "quota_download_exhausted" => "Квота приёма исчерпана",
        "quota_upload_exhausted" => "Квота отдачи исчерпана",
        "quota_both_exhausted" => "Квоты приёма и отдачи исчерпаны",
        "quota_exhausted" => "Квота трафика исчерпана",
        "paused" => "Передача данных приостановлена",
        _ => "Передача данных разрешена"
    };
    public static bool Blocked(string value) => value is "quota_both_exhausted" or "quota_exhausted" or "quota_download_exhausted" or "quota_upload_exhausted" or "paused";
    public static string? Message(string value) => value switch
    {
        "available" => "Передача данных снова разрешена сервером.",
        "quota_both_exhausted" => "Квоты приёма и отдачи исчерпаны. Обратитесь к администратору, выдавшему доступ; после восстановления квот передача возобновится автоматически.",
        "quota_exhausted" => "Квота трафика исчерпана. Передача данных приостановлена. Обратитесь к администратору, выдавшему доступ; после восстановления квоты передача возобновится автоматически.",
        "quota_download_exhausted" => "Квота приёма исчерпана. Скачивание на устройство остановлено; работа соединений может быть нарушена в обоих направлениях. Обратитесь к администратору, выдавшему доступ.",
        "quota_upload_exhausted" => "Квота отдачи исчерпана. Отправка с устройства остановлена; работа соединений может быть нарушена в обоих направлениях. Обратитесь к администратору, выдавшему доступ.",
        "paused" => "Передача данных временно приостановлена сервером. Если ограничение сохраняется, обратитесь к администратору, выдавшему доступ.",
        _ => null
    };
}

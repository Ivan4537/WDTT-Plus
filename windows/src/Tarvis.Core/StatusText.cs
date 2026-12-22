using System.Text;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class RuntimeChangedException() : InvalidOperationException("Runtime changed before conditional start");
public sealed class RuntimeBusyException() : InvalidOperationException("Runtime is not ready for this operation");
public sealed class HashCheckCooldownException() : InvalidOperationException("Hash check cooldown");

public static class StatusText
{
    public static string State(string code) => code switch
    {
        "proxy_ready" => "Прокси готов", "vpn_ready" => "VPN подключён", "connecting" => "Подключение", "disconnected" => "Отключено",
        "waiting_network" => "Ожидание сети", "suspended" => "Приостановлено до пробуждения", "user_interaction_required" => "Требуется действие пользователя",
        "trusted_network" => "Доверенная Wi-Fi сеть: VPN ожидает", "trusted_resume_required" => "Ожидание восстановления VPN после доверенной сети",
        "checking_hashes" => "Проверка VK-хешей", "hash_check_complete" => "Проверка VK-хешей завершена",
        "other_user_active" => "Подключение другого пользователя",
        "vpn_conflict" => "Другой VPN активен", "error" => "Ошибка подключения", _ => "Сервис недоступен"
    };
    public static string Hash(string code) => code switch
    {
        "pending" => "ожидание", "checking" => "проверяется", "ok" => "соединение с ВК проверено", "dead" => "не удалось присоединиться к звонку",
        "captcha" => "требуется проверка ВК", "auth_required" => "требуется вход в ВК", "access_required" => "нужно подтвердить доступ ВК", "blocked" => "анонимный вход запрещён",
        "full" => "звонок заполнен", "limited" => "ограничение частоты запросов", "network" => "ошибка сети",
        "cancelled" => "проверка прервана", _ => "ошибка проверки"
    };
    public static string Probe(string code) => code switch
    {
        "https_ok" => "HTTPS подтверждён", "http_status" => "сайт вернул другой HTTP-статус", "timeout" => "время ожидания истекло",
        "dns_ok" => "имя сайта разрешено Windows (возможен кеш)", "dns_failed" => "не удалось разрешить имя сайта",
        "dns_config_ok" => "DNS адаптера использует маршрут VPN", "dns_config_missing" => "у адаптера VPN нет DNS IPv4",
        "dns_config_unavailable" => "не удалось прочитать DNS адаптера", "dns_route_mismatch" => "маршрут DNS не относится к VPN",
        "route_ok" => "маршруты адресов сайта относятся к VPN", "route_mismatch" => "маршрут сайта обходит полный VPN",
        "route_split" => "часть адресов сайта вне VPN по раздельной маршрутизации",
        "route_unavailable" => "Windows не подтвердила маршрут сайта", "target_outside_vpn" => "сайт вне VPN; HTTPS через VPN не проверялся",
        "not_checked" => "не проверялось из-за результата предыдущего этапа",
        _ when NetworkFailure.Detail(code) is { } detail => detail,
        _ => "соединение не подтверждено"
    };
    public static string Error(string code) => code switch
    {
        "hash_check_cooldown" => "Проверка недавно запускалась. Подождите 30 секунд перед повтором.",
        "other_windows_user" => "TARVIS уже используется другой учётной записью Windows. Отключите соединение в той учётной записи, прежде чем запускать своё.",
        _ when LocalServiceAccess.KnownCode(code) => LocalServiceAccess.Message(code),
        _ when code.StartsWith("sharing_", StringComparison.Ordinal) => VpnSharingPolicy.Message(code),
        "other_vpn_active" => VpnCoexistence.Message,
        "proxy_network_unavailable" => "Выбранная сеть прокси недоступна. Подключитесь к ней, включите точку доступа или выберите другую сеть в настройках прокси.",
        "proxy_firewall" => "Не удалось разрешить сетевой прокси в брандмауэре Windows. Проверьте сетевые ограничения и политики компьютера.",
        "proxy_firewall_policy" => "Политика Windows запрещает применять локальные правила брандмауэра. Разрешение для сетевого прокси должен настроить администратор компьютера.",
        "remote_management_active" => "Есть активное подключение RDP или WinRM. Полный VPN может прервать удалённый доступ. Требуется отдельное подтверждение.",
        "runtime_busy" => "Действие недоступно в текущем состоянии или подключение изменилось. Обновите состояние и повторите действие.",
        "hash_check_busy" => "Для проверки сохранённых VK-хешей сначала отключите текущее подключение или дождитесь окончания уже запущенной проверки.",
        "invalid_request" => "Сервис отклонил параметры. Проверьте профиль.",
        "cancelled" => "Действие прервано.", "ipc_version_mismatch" => "Обновите приложение и сервис до одной версии.",
        _ => "Сервис не выполнил действие. Проверьте его установку и параметры профиля."
    };
}

public static class DiagnosticReport
{
    // Отчёт не принимает профиль: адрес сервера, UUID, имена и секреты исключены по конструкции.
    public static string Build(ServiceSnapshot? state, ProxyCheck? check, long? now = null)
    {
        var version = typeof(DiagnosticReport).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        var text = new StringBuilder($"TARVIS для Windows {version}\nIPC: {PipeProtocol.Version}\nОС: {Environment.OSVersion.Version}\nАрхитектура: {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}\n");
        text.AppendLine("Сервис: " + StatusText.State(state?.State ?? ""));
        if (state != null)
        {
            text.AppendLine($"Поколение: {state.Generation}");
            if (state.Slot is >= 0 and <= 2) text.AppendLine($"Профиль операции: {state.Slot + 1}");
            text.AppendLine("Исходная сеть: " + NetworkAccessPolicy.InterfaceLabel(state.InterfaceType));
            if (state.State == "waiting_network") text.AppendLine("Причина ожидания сети: " + ConnectionPresentation.Summary(state));
            text.AppendLine("Режим: " + (state.Mode is "vpn" or "auto" or "socks5" or "http" ? state.Mode : "не активен"));
            if (state.Slot is >= 0 and <= 2) text.AppendLine("ВК, последний запуск: " + VkAccountDiagnostics.Mode(state.VkAuthorized, state.VkTeams));
            if (state.VkTeams && state.TeamsIssues != null)
                foreach (var teams in state.TeamsIssues.Take(16).Where(TeamsDiagnostics.Valid)) text.AppendLine(TeamsDiagnostics.Log(teams));
            if (VkConnectionIssue.FromSnapshot(state) is { Length: > 0 } vkIssue)
            {
                text.AppendLine("Код ВК: " + vkIssue);
                text.AppendLine("Причина ВК: " + VkConnectionIssue.Message(vkIssue));
            }
            if (state.Mode == "vpn") text.AppendLine("Маршрутизация: " + RoutingPresentation.Description(state.RoutingMode));
            if (RoutingDiagnostics.Report(state) is { Length: > 0 } routing) text.AppendLine(routing);
            if (state.PendingCaptchas is > 0 and <= 4) text.AppendLine($"Ожидают действия CAPTCHA: {state.PendingCaptchas}");
            text.AppendLine("Локальный транспорт: " + (state.RuntimeVersion == RuntimeContract.Version ? $"v{RuntimeContract.Version}, совместим со службой" : "совместимость не подтверждена"));
            text.AppendLine("Рабочий путь: " + RuntimePathSample.Describe(state.TransportPath));
            foreach (var item in (state.HashChecks ?? []).Where(x => x.Index is >= 1 and <= 4).Take(4)) text.AppendLine($"VK-хеш {item.Index}: {StatusText.Hash(item.State)}");
        }
        long reportTime = now ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool currentCheck = ConnectionDiagnostics.IsCurrent(state, check, reportTime);
        if (ConnectionDiagnostics.IsForConnection(state, check, reportTime))
        {
            text.AppendLine((currentCheck ? "Проверка подключения: " : "Предыдущая проверка подключения (устарела; не подтверждает текущее состояние): ") +
                DateTimeOffset.FromUnixTimeSeconds(check!.CheckedAt).ToString("u"));
            foreach (var item in check.Results.Take(8))
            {
                string? label = item.Protocol switch { "vpn" => "VPN", "socks5" => "SOCKS5", "http" => "HTTP CONNECT",
                    "dns_config" => "Настройка DNS", "dns" => "DNS Windows", "route" => "Маршрут сайта", _ => null };
                if (label == null || item.Milliseconds is < 0 or > 10000) continue;
                text.AppendLine($"{label}: {(currentCheck ? "" : "при предыдущей проверке: ")}{StatusText.Probe(item.Code)}, {item.Milliseconds} мс" +
                    (item.HttpStatus is >= 100 and <= 599 ? $", HTTP {item.HttpStatus}" : ""));
            }
        }
        else text.AppendLine("Подключение: нет актуальной проверки (результат действует две минуты)");
        text.AppendLine("Сайт проверки: " + ProxyDiagnostics.Target);
        bool vpnConfigured = state?.Mode == "vpn" && state.VpnInterfaceIndex != 0 && state.State is "vpn_ready" or "suspended" or "waiting_network";
        text.AppendLine("Настройка DNS VPN: " + (vpnConfigured ? "подтверждена службой; результаты отдельной проверки см. выше" : "не подтверждена"));
        text.AppendLine("Маршруты и WFP: " + (vpnConfigured ? "настройка подтверждена службой; прохождение трафика см. в проверке HTTPS" : "нет подтверждённой настройки VPN"));
        text.AppendLine("Локальный прокси: " + (state?.State == "proxy_ready" && state.ProxyPort is >= 1024 and <= 65535
            ? (state.ProxyAccess == "lan" ? $"сетевой порт {state.ProxyPort}" : $"127.0.0.1:{state.ProxyPort}") + $"; режим {(state.Mode is "auto" or "socks5" or "http" ? state.Mode : "не определён")}; вход {(state.ProxyAuthentication ? "требуется" : "не требуется")}; доступ {(state.ProxyAccess == "both" ? "компьютер и сеть" : state.ProxyAccess == "lan" ? "сеть" : "этот компьютер")}" : "нет готового прокси"));
        text.AppendLine("Раздача VPN: " + (state?.Sharing?.State switch
        {
            "ready" => "настроена; защита выхода вне VPN включена", "preparing" => "подготовка",
            "paused" => "приостановлена; защита сохраняется", "error" => "ошибка настройки; требуется проверка",
            _ => state == null || state.State == "other_user_active" ? "состояние недоступно" : "не включена"
        }));
        if (state?.Sharing is { Code.Length: > 0 } sharing)
        {
            text.AppendLine("Состояние раздачи: " + VpnSharingPolicy.Message(sharing.Code));
            if (SharingDiagnostics.Detail(state.Logs) is { } detail) text.AppendLine(detail);
        }
        // Raw logs can contain endpoint addresses even after secret redaction.
        // Keep them in the separately requested log export, not this report.
        if (state?.State == "error") text.AppendLine("Подробности ошибки: журнал подключения.");
        text.AppendLine(state?.Mode == "vpn" && state.VpnInterfaceIndex != 0 && state.State is "suspended" or "waiting_network"
            ? "VPN приостановлен: адаптер, маршрут IPv4, DNS и защита от обхода сохранены"
            : state?.State == "vpn_ready" && state.VpnInterfaceIndex != 0
            ? "VPN: Wintun + WireGuard; маршрут IPv4, DNS и защита от обхода включены; IPv6 заблокирован"
            : state == null || state.State == "other_user_active" ? "Состояние системного VPN недоступно" : "Системный VPN не активен");
        if (state?.Workers is { } workers && RuntimeTelemetryTracker.Fresh(workers, now ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()) &&
            state.State is "connecting" or "proxy_ready" or "vpn_ready" or "waiting_network" or "suspended")
        {
            int eligible = state.State is "proxy_ready" or "vpn_ready" ? workers.Eligible : 0;
            text.AppendLine($"Потоки: задано {workers.Requested}; зарегистрировано {workers.Registered}; допущено к передаче {eligible}");
            text.AppendLine("Количество потоков отражает состояние транспорта, а не отдельную проверку трафика каждого канала.");
            text.AppendLine("Версия удалённого сервера: " + (workers.ServerVersionState switch
            {
                "reported" => $"v{workers.ServerVersion}, сообщена сервером при обмене конфигурацией",
                "conflict" => "ответы рабочих каналов содержат разные версии; версия не подтверждена",
                _ => "сервер не сообщил однозначную версию"
            }));
        }
        else text.AppendLine("Потоки и версия удалённого сервера: нет актуальных данных транспорта");
        text.AppendLine("Внешний IP: не проверен");
        return text.ToString();
    }
    public static string Logs(ServiceSnapshot? state, string filter = "all") => string.Join('\n',
        (state?.Logs ?? []).Where(x => filter == "all" || filter == "problems" && x.Level is "error" or "warning" || x.Level == filter).TakeLast(50)
        .Select(x => $"#{x.Sequence} [{(x.Level is "info" or "warning" or "error" ? x.Level : "info")}] [{(x.Slot is { } slot ? "Профиль " + (slot + 1) : "Общие")}] {new Redactor([]).Clean(x.Message)}" + (x.Repeats > 1 ? $" ×{x.Repeats}" : "")));
}

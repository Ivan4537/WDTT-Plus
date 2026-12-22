using Tarvis.Protocol;

namespace Tarvis.Core;

// Presentation uses only the service's bounded state and already protected log.
// It never guesses that a failed connection was a password or server failure.
public static class ConnectionPresentation
{
    public static bool CanStop(string? state) => state is "connecting" or "proxy_ready" or "vpn_ready" or
        "waiting_network" or "suspended" or "trusted_network" or "trusted_resume_required" or
        "checking_hashes";

    public static bool CanStopRuntime(ServiceSnapshot? value) => CanStop(value?.State) ||
        value is { State: "user_interaction_required", PendingCaptchas: > 0 };

    public static string RuntimeAction(ServiceSnapshot? value) => CanStopRuntime(value) && HashCheckPresentation.HasResults(value)
        ? "Остановить проверку" : value?.State == "user_interaction_required" && !CanStopRuntime(value)
            ? "Подключить" : Action(value?.State);

    public static bool InProgress(string? state) => state is "connecting" or "checking_hashes";

    public static bool PreparingSharing(ServiceSnapshot? value) => value?.Sharing?.State == "preparing" && CanStop(value.State);
    public static string HeaderStateLabel(ServiceSnapshot value)
    {
        if (!PreparingSharing(value)) return StateLabel(value);
        return value.State switch
        {
            "connecting" or "vpn_ready" when value.Sharing?.Code == "stopping_hotspot" => "Отключаемся…",
            "connecting" => "Подключаемся…",
            "vpn_ready" => "Настраиваем раздачу…",
            _ => StatusText.State(value.State)
        };
    }

    public static string StateLabel(ServiceSnapshot value)
    {
        if (PreparingSharing(value) && value.State is "vpn_ready" or "connecting") return VpnSharingPolicy.Progress(value.Sharing);
        if (value.State != "vpn_ready") return StatusText.State(value.State);
        if (value.Sharing is { InterfaceId: VpnSharingPolicy.MobileHotspot, State: "ready" } mobile)
            return MobileWaitingForTransport(value) ? "Хот-спот · ожидаем канал VPN" :
                mobile.IncludesHost ? "VPN компьютера и хот-спота" : "VPN для устройств хот-спота";
        return StatusText.State(value.State);
    }

    public static string Action(string? state) => state == "checking_hashes" ? "Остановить проверку" : state == "connecting" ? "Отменить" :
        CanStop(state) ? "Отключить" : state is "error" or "vpn_conflict" ? "Повторить" : "Подключить";

    public static string Missing(Profile profile, bool requireHashes = true)
    {
        if (string.IsNullOrWhiteSpace(profile.Connection.Host)) return "Добавьте адрес сервера в параметрах подключения.";
        if (string.IsNullOrEmpty(profile.Connection.Password)) return "Добавьте пароль подключения, выданный владельцем сервера.";
        if (requireHashes && !profile.VkTeams && string.IsNullOrWhiteSpace(profile.Connection.Hashes)) return profile.Managed
            ? "Для подключения нужны VK-хеши. Откройте «Доступ и хеши» и выберите способ заполнения."
            : "Добавьте VK-хеши или ссылки звонков в параметрах подключения.";
        return "";
    }

    public static bool HasConnection(Profile profile) => profile.Managed || profile.Connection.Host.Length > 0 || profile.Connection.Password.Length > 0;

    public static bool CanShowHotspotCredentials(ServiceSnapshot? value) => value is
        { State: "vpn_ready", Sharing: { InterfaceId: VpnSharingPolicy.MobileHotspot, State: "ready", Address.Length: > 0 } };

    public static bool MobileWaitingForTransport(ServiceSnapshot? value) => value?.Sharing is { InterfaceId: VpnSharingPolicy.MobileHotspot, State: "ready" } &&
        (value.Workers is not { Eligible: > 0 } || string.IsNullOrEmpty(value.TransportPath));

    public static string Summary(ServiceSnapshot? value)
    {
        if (value == null) return "Проверяем локальную службу подключения…";
        if (TeamsDiagnostics.Current(value) is { } teams) return TeamsDiagnostics.Message(teams);
        if (value.PendingCaptchas > 0) return HashCheckPresentation.HasResults(value)
            ? "Для проверки сохранённых VK-хешей требуется CAPTCHA. Откройте её; после ответа проверка продолжится."
            : "Откройте текущую CAPTCHA. После ответа подключение продолжится.";
        if (VkConnectionIssue.FromSnapshot(value) is { Length: > 0 } vkIssue) return VkConnectionIssue.Message(vkIssue);
        if (value.State is "vpn_ready" or "proxy_ready" && TrafficAvailability.Blocked(value.TrafficStatus)) return TrafficAvailability.Message(value.TrafficStatus)!;
        if (PreparingSharing(value) && value.State is "vpn_ready" or "connecting") return VpnSharingPolicy.Progress(value.Sharing);
        return value.State switch
        {
            "other_user_active" => StatusText.Error("other_windows_user"),
            "connecting" => "Соединяемся с сервером. Дождитесь готовности или отмените подключение.",
            "vpn_conflict" => VpnCoexistence.Message,
            "checking_hashes" => "Проверяем доступность VK-хешей…",
            "vpn_ready" when value.Sharing?.InterfaceId == VpnSharingPolicy.MobileHotspot =>
                MobileWaitingForTransport(value) ? "Хот-спот настроен. TARVIS ожидает доступный канал до сервера VPN." :
                value.Sharing.IncludesHost ? "Устройства хот-спота используют VPN. Компьютер подключён по правилам профиля." :
                "VPN используется для мобильного хот-спота. Для интернета самого компьютера сохраняются основные маршруты Windows.",
            "vpn_ready" => "VPN защищает трафик Windows. Доступ в интернет можно проверить в диагностике.",
            "proxy_ready" => value.ProxyAccess == "lan" ? "Прокси готов для устройств в выбранной сети. Адрес и способы подключения показаны ниже."
                : value.ProxyAccess == "both" ? "Прокси готов для этого компьютера и устройств в выбранной сети. Адреса показаны ниже."
                : $"Прокси готов на 127.0.0.1:{value.ProxyPort}. Укажите его в нужной программе; VPN TARVIS выключен.",
            "waiting_network" => value.Mode != "vpn" && ProxyNetworking.IncludesLan(value.ProxyAccess)
                ? "Ожидание сети. Проверьте интернет-подключение и выбранную сеть прокси; запуск продолжится автоматически."
                : value.Logs.LastOrDefault(entry => entry.Code == "network_access" && entry.Slot == value.Slot)?.Message ??
                    "Нет подходящего подключения к провайдеру. Проверьте Wi-Fi, Ethernet, USB-раздачу, модем или PPPoE. Попытка продолжится автоматически; причины выбора сети доступны в отчёте подключения.",
            "suspended" => "Подключение приостановлено до пробуждения компьютера.",
            "trusted_network" => "В этой Wi-Fi сети VPN приостановлен согласно вашим настройкам.",
            "trusted_resume_required" => "Нужно повторно проверить доступ профиля для возобновления VPN.",
            "user_interaction_required" => HashCheckPresentation.HasResults(value)
                ? "Проверка VK-хешей остановлена: ВК запросил CAPTCHA. Запрос проверки уже закрыт; повторите проверку хешей, чтобы получить новый запрос."
                : "Подключение остановлено: ВК запросил CAPTCHA. Запрос проверки уже закрыт. Нажмите «Подключить», чтобы повторить подключение и открыть актуальную проверку, если ВК её запросит.",
            "hash_check_complete" => "Проверка VK-хешей завершена. Результаты доступны в диагностике.",
            "error" => Failure(value),
            _ => "Подключение выключено. Нажмите «Подключить», когда профиль будет настроен."
        };
    }

    public static string Failure(ServiceSnapshot value)
    {
        // The source is the latest snapshot of the same generation. Caller also
        // removes current profile secrets before this text reaches the window.
        // A timeout can enter the error state through a warning. Prefer the
        // latest failure over an older error left in the bounded service log.
        if (TeamsDiagnostics.Current(value) is { } teams) return TeamsDiagnostics.Message(teams);
        if (VkConnectionIssue.FromSnapshot(value) is { Length: > 0 } vkIssue) return VkConnectionIssue.Message(vkIssue);
        var failure = value.Logs.LastOrDefault(x => x.Level is "error" or "warning");
        if (failure?.Code is "proxy_firewall" or "proxy_firewall_policy") return StatusText.Error(failure.Code);
        if (VpnSharingPolicy.KnownCode(failure?.Code) && failure!.Code != "sharing_mobile_failed")
            return VpnSharingPolicy.Message(failure.Code);
        string message = failure?.Message ?? "";
        message = new Redactor([]).Clean(message);
        if (message.Length == 0 || message.StartsWith("[protected", StringComparison.Ordinal))
            return "Подключение не удалось. Откройте журнал для подробностей и повторите попытку.";
        return message[..Math.Min(message.Length, 420)] + " Откройте журнал для подробностей.";
    }
}

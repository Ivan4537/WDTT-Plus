using Tarvis.Protocol;

namespace Tarvis.Core;

public enum ConnectionHeaderTone { Neutral, Progress, Ready, Attention, Error }

public sealed record ConnectionHeaderState(string Label, ConnectionHeaderTone Tone);

// Describes the running connection, independently of the profile being edited.
public static class ConnectionHeaderPresentation
{
    public static ConnectionHeaderState Create(ServiceSnapshot? state, bool available = true,
        bool connecting = false, bool stopping = false)
    {
        if (!available) return new("Служба недоступна", ConnectionHeaderTone.Error);
        if (stopping) return new("Отключаемся…", ConnectionHeaderTone.Progress);
        if (state == null) return new("Проверяем службу…", ConnectionHeaderTone.Neutral);
        if (ConnectionPresentation.PreparingSharing(state))
            return new(ConnectionPresentation.HeaderStateLabel(state), ConnectionHeaderTone.Progress);
        if (connecting || state.State == "connecting") return new("Подключаемся…", ConnectionHeaderTone.Progress);
        if (state.State is "vpn_ready" or "proxy_ready" && TrafficAvailability.Blocked(state.TrafficStatus))
            return new(state.State == "vpn_ready" ? "VPN · трафик ограничен" : "Прокси · трафик ограничен", ConnectionHeaderTone.Attention);
        if (state.State == "vpn_ready")
        {
            if (state.Sharing is { State: "error" }) return new("VPN · раздача не готова", ConnectionHeaderTone.Attention);
            if (state.Sharing is { State: "paused" }) return new("VPN · раздача на паузе", ConnectionHeaderTone.Attention);
            if (state.Sharing is { State: "ready" } sharing)
            {
                if (ConnectionPresentation.MobileWaitingForTransport(state))
                    return new("Хот-спот · ожидаем VPN", ConnectionHeaderTone.Attention);
                return new(sharing.InterfaceId == VpnSharingPolicy.MobileHotspot && !sharing.IncludesHost
                    ? "VPN · только устройства" : "VPN · компьютер и устройства", ConnectionHeaderTone.Ready);
            }
            return new("VPN подключён", ConnectionHeaderTone.Ready);
        }
        if (state.State == "proxy_ready") return new(state.ProxyAccess switch
        {
            "both" => "Прокси · компьютер и сеть", "lan" => "Прокси · устройства", _ => "Прокси готов"
        }, ConnectionHeaderTone.Ready);
        return state.State switch
        {
            "error" => new("Ошибка подключения", ConnectionHeaderTone.Error),
            "vpn_conflict" => new("Другой VPN активен", ConnectionHeaderTone.Error),
            "checking_hashes" => new("Проверяем VK-хеши…", ConnectionHeaderTone.Progress),
            "user_interaction_required" => new(state.PendingCaptchas > 0 ? "Нужна CAPTCHA" : "Требуется действие", ConnectionHeaderTone.Attention),
            "trusted_network" => new("VPN на паузе · доверенная сеть", ConnectionHeaderTone.Attention),
            "trusted_resume_required" => new("Нужно возобновить VPN", ConnectionHeaderTone.Attention),
            "suspended" => new("Подключение на паузе", ConnectionHeaderTone.Attention),
            "waiting_network" => new("Ожидаем сеть", ConnectionHeaderTone.Attention),
            "other_user_active" => new("Подключён другой пользователь", ConnectionHeaderTone.Attention),
            "hash_check_complete" => new("VK-хеши проверены", ConnectionHeaderTone.Neutral),
            _ => new(StatusText.State(state.State), ConnectionHeaderTone.Neutral)
        };
    }
}

using Tarvis.Protocol;

namespace Tarvis.Core;

public enum TrayIndicator { Stopped, Connecting, Vpn, Proxy, Attention, Error }
public enum TrayConnectionIntent { Connect, Cancel, Disconnect, StopCheck }

public sealed record TrayConnectionAction(TrayConnectionIntent Intent, string Label, string Help, bool Enabled,
    int? Slot, Guid InstanceId, long Generation)
{
    // A native popup keeps the action the user saw. Never reinterpret a stale
    // Connect as Disconnect, or stop a replacement session/profile.
    public bool CanExecute(TrayConnectionAction? current) => Enabled && current is { Enabled: true } &&
        Intent == current.Intent && Slot == current.Slot && InstanceId == current.InstanceId && Generation == current.Generation;
}

public sealed record TrayProfile(int Slot, string Label, bool Selected, bool Active);
public sealed record TrayOptionalAction(string Placement, string Label);
public sealed record TrayPresentation(string State, string Tooltip, TrayConnectionAction Connection,
    bool CanSelect, IReadOnlyList<TrayProfile> Profiles)
{
    public TrayIndicator Indicator { get; init; }
    public IReadOnlyList<TrayOptionalAction> OptionalActions { get; init; } = [];
    public bool CanOpenActions { get; init; }
    public bool CanOpenCaptcha { get; init; }
    public static TrayPresentation Create(ProfileStore store, ServiceSnapshot? snapshot, bool serviceAvailable,
        bool vaultAvailable, bool busy, bool requestPending, bool stopping, IReadOnlyList<RemoteOptionalAction>? actions = null, bool modal = false,
        string? serviceAccessCode = null, uint? hotspotClientCount = null, uint? hotspotClientMaximum = null)
    {
        store.Validate();
        bool active = serviceAvailable && ConnectionPresentation.CanStopRuntime(snapshot);
        int? activeSlot = active ? snapshot?.Slot : null;
        var profiles = store.Profiles.Select(p => new TrayProfile(p.Slot, p.DisplayName, p.Slot == store.SelectedSlot, p.Slot == activeSlot)).ToArray();
        bool trafficBlocked = active && snapshot != null && TrafficAvailability.Blocked(snapshot.TrafficStatus);
        bool sharingPreparing = snapshot?.State is "connecting" or "vpn_ready" && ConnectionPresentation.PreparingSharing(snapshot);
        bool waitingForTransport = snapshot?.State == "vpn_ready" && ConnectionPresentation.MobileWaitingForTransport(snapshot);
        bool sharingNeedsAttention = snapshot is { State: "vpn_ready", Sharing.State: "paused" or "error" };
        string state = !serviceAvailable
            ? LocalServiceAccess.KnownCode(serviceAccessCode) ? LocalServiceAccess.Title(serviceAccessCode) : "Сервис недоступен"
            : sharingPreparing && snapshot?.Sharing?.Code == "stopping_hotspot" ? VpnSharingPolicy.Progress(snapshot.Sharing)
            : stopping ? "Останавливаем подключение…"
            : trafficBlocked ? TrafficAvailability.Title(snapshot!.TrafficStatus)
            : requestPending && !active ? "Подключаемся…"
            : snapshot is { State: "vpn_ready", Sharing.State: "paused" } ? "VPN подключён · раздача приостановлена"
            : sharingNeedsAttention ? "VPN подключён · раздача требует внимания"
            : snapshot != null ? ConnectionPresentation.StateLabel(snapshot) : StatusText.State("");
        string current = profiles[activeSlot is >= 0 and < 3 ? activeSlot.Value : store.SelectedSlot].Label;
        string devices = serviceAvailable && !stopping && ConnectionPresentation.CanShowHotspotCredentials(snapshot) && hotspotClientCount is uint count
            ? hotspotClientMaximum is > 0 ? $" · {count} из {hotspotClientMaximum} устройств" : $" · Устройств: {count}"
            : "";
        bool stopInProgress = stopping || sharingPreparing && snapshot?.Sharing?.Code == "stopping_hotspot";
        var connection = ConnectionAction(store, snapshot, serviceAvailable, vaultAvailable, busy, requestPending, stopInProgress, modal, serviceAccessCode, state);
        return new(state, $"TARVIS · {state}{devices} · {current}", connection,
            !busy && vaultAvailable && !requestPending && !stopInProgress && !modal, profiles)
        {
            OptionalActions = new[] { "tunnel", "about" }.Select(placement => actions?.FirstOrDefault(action => action.Placement == placement && action.ButtonVisible))
                .OfType<RemoteOptionalAction>().Select(action => new TrayOptionalAction(action.Placement, action.Label)).ToArray(),
            CanOpenActions = !busy && !requestPending && !stopping && !modal,
            CanOpenCaptcha = serviceAvailable && snapshot?.PendingCaptchas > 0 && !busy && !stopInProgress && !modal,
            Indicator = !serviceAvailable ? TrayIndicator.Error : stopping ? TrayIndicator.Connecting :
                trafficBlocked || sharingNeedsAttention ? TrayIndicator.Attention :
                sharingPreparing || waitingForTransport ? TrayIndicator.Connecting :
                snapshot?.State switch {
                    "vpn_ready" => TrayIndicator.Vpn,
                    "proxy_ready" => TrayIndicator.Proxy,
                    "connecting" or "checking_hashes" => TrayIndicator.Connecting,
                    "user_interaction_required" or "vpn_conflict" or "waiting_network" => TrayIndicator.Attention,
                    "error" => TrayIndicator.Error,
                    _ => requestPending ? TrayIndicator.Connecting : TrayIndicator.Stopped
                }
        };
    }

    private static TrayConnectionAction ConnectionAction(ProfileStore store, ServiceSnapshot? snapshot, bool available,
        bool vault, bool busy, bool pending, bool stopping, bool modal, string? accessCode, string state)
    {
        bool active = available && ConnectionPresentation.CanStopRuntime(snapshot);
        bool checking = active && (snapshot?.State == "checking_hashes" || HashCheckPresentation.HasResults(snapshot));
        bool cancelling = pending || snapshot?.State == "connecting" || ConnectionPresentation.PreparingSharing(snapshot);
        var intent = checking ? TrayConnectionIntent.StopCheck : cancelling ? TrayConnectionIntent.Cancel :
            active ? TrayConnectionIntent.Disconnect : TrayConnectionIntent.Connect;
        int slot = active && snapshot?.Slot is >= 0 and < 3 ? snapshot.Slot.Value : store.SelectedSlot;
        string label = stopping ? "Отключаемся…" : checking ? "Остановить проверку" : cancelling ? "Отменить подключение" : active ? "Отключить" :
            !available ? "Недоступно" : snapshot == null ? "Проверяем…" : snapshot.State == "other_user_active" ? "Подключение занято" :
            snapshot.State is "error" or "vpn_conflict" ? "Повторить подключение" : "Подключить";
        string missing = ConnectionPresentation.Missing(store.Profiles[slot], requireHashes: false);
        bool enabled = !stopping && !modal && (pending || available && snapshot != null &&
            snapshot.State != "other_user_active" && (active || vault && !busy && missing.Length == 0));
        string detail = stopping ? "Дождитесь завершения отключения." : modal ? "Сначала завершите действие в открытом окне TARVIS." :
            pending ? "Отменить текущую попытку подключения." : !available ? LocalServiceAccess.Message(accessCode) :
            snapshot == null ? "Дождитесь получения состояния службы подключения." :
            snapshot.State == "other_user_active" ? StatusText.Error("other_windows_user") :
            checking ? "Остановить текущую проверку VK-хешей." : cancelling ? "Отменить запуск подключения и раздачи VPN." :
            active ? $"Остановить действующее подключение «{store.Profiles[slot].DisplayName}»." :
            !vault ? "Сохранённые профили недоступны. Откройте TARVIS для подробностей." : busy ? "Дождитесь завершения текущей операции." :
            missing.Length > 0 ? missing : $"Подключить профиль «{store.Profiles[slot].DisplayName}».";
        return new(intent, label, state + "\n" + detail, enabled, slot, snapshot?.InstanceId ?? Guid.Empty, snapshot?.Generation ?? 0);
    }
}

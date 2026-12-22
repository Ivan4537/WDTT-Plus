using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class TrayPresentationTests
{
    [Fact]
    public void OptionalMenuIsEmptyUntilTheCatalogOffersVisibleActions()
    {
        var none = TrayPresentation.Create(Store(), Snapshot("disconnected"), true, true, false, false, false);
        Assert.Empty(none.OptionalActions);
        var actions = new[] {
            new RemoteOptionalAction("about", "", "", "Dynamic second", "", "", true),
            new RemoteOptionalAction("profile", "", "", "Profile only", "", "", true),
            new RemoteOptionalAction("tunnel", "", "", "Hidden", "", "", false),
            new RemoteOptionalAction("tunnel", "", "", "Dynamic first", "", "", true)
        };
        var view = TrayPresentation.Create(Store(), Snapshot("disconnected"), false, true, false, false, false, actions);
        Assert.Equal(new[] { "Dynamic first", "Dynamic second" }, view.OptionalActions.Select(action => action.Label));
        Assert.True(view.CanOpenActions); // Service installation is independent of optional HTTPS actions.
        Assert.False(TrayPresentation.Create(Store(), null, true, true, false, false, false, actions, modal: true).CanOpenActions);
        Assert.False(TrayPresentation.Create(Store(), null, true, true, true, false, false, actions).CanOpenActions);
        Assert.Empty(TrayPresentation.Create(Store(), null, true, true, false, false, false, []).OptionalActions);
    }
    private static ProfileStore Store()
    {
        var store = new ProfileStore(); store.Profiles[0].Name = "Дом & работа"; store.Profiles[1].Name = "Другой сервер";
        foreach (var profile in store.Profiles) { profile.Connection.Host = "vpn.example.org"; profile.Connection.Password = "test-private-password"; }
        return store;
    }
    private static ServiceSnapshot Snapshot(string state, int slot = 0) => new(state, slot, 1, "vpn", "Ethernet", []);
    private static TrayPresentation Present(ProfileStore? store = null, string state = "disconnected", int slot = 0,
        bool available = true, bool vault = true, bool busy = false, bool pending = false, bool stopping = false)
        => TrayPresentation.Create(store ?? Store(), Snapshot(state, slot), available, vault, busy, pending, stopping);

    [Fact] public void RenamedProfilesAndActiveSelectionArePresentedWithoutSecrets()
    {
        var store = Store(); store.SelectedSlot = 1;
        var view = Present(store, "vpn_ready");
        Assert.Equal("Дом & работа", view.Profiles[0].Label); Assert.True(view.Profiles[0].Active);
        Assert.True(view.Profiles[1].Selected); Assert.False(view.Profiles[1].Active);
        Assert.Contains("Дом & работа", view.Tooltip);
        Assert.Equal(TrayConnectionIntent.Disconnect, view.Connection.Intent);
        Assert.Equal(0, view.Connection.Slot);
        Assert.Contains("Дом & работа", view.Connection.Help);
        Assert.True(view.Connection.Enabled); Assert.DoesNotContain("test-private-password", view.ToString());
    }
    [Theory]
    [InlineData("disconnected", TrayConnectionIntent.Connect, "Подключить")]
    [InlineData("error", TrayConnectionIntent.Connect, "Повторить подключение")]
    [InlineData("vpn_conflict", TrayConnectionIntent.Connect, "Повторить подключение")]
    [InlineData("vpn_ready", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("proxy_ready", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("connecting", TrayConnectionIntent.Cancel, "Отменить подключение")]
    [InlineData("checking_hashes", TrayConnectionIntent.StopCheck, "Остановить проверку")]
    [InlineData("trusted_network", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("trusted_resume_required", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("waiting_network", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("suspended", TrayConnectionIntent.Disconnect, "Отключить")]
    [InlineData("hash_check_complete", TrayConnectionIntent.Connect, "Подключить")]
    [InlineData("user_interaction_required", TrayConnectionIntent.Connect, "Подключить")]
    public void ActionsMatchRuntime(string state, TrayConnectionIntent intent, string label)
    {
        var view = Present(state: state);
        Assert.True(view.Connection.Enabled); Assert.Equal(intent, view.Connection.Intent); Assert.Equal(label, view.Connection.Label);
        Assert.Contains(view.State, view.Connection.Help);
    }
    [Fact] public void BusyOrUnavailableServiceCannotConnectButCanCancelPendingStart()
    {
        Assert.False(Present(available: false).Connection.Enabled); Assert.False(Present(vault: false).Connection.Enabled);
        Assert.False(Present(busy: true).Connection.Enabled); Assert.False(Present(busy: true).CanSelect);
        var view = Present(busy: true, pending: true, available: false);
        Assert.True(view.Connection.Enabled); Assert.Equal("Отменить подключение", view.Connection.Label);
        Assert.Equal(TrayConnectionIntent.Cancel, view.Connection.Intent);
        Assert.False(Present(state: "vpn_ready", stopping: true).Connection.Enabled);
        Assert.Equal("Отключаемся…", Present(state: "vpn_ready", stopping: true).Connection.Label);
    }
    [Fact] public void EmptyProfileDoesNotOfferConnect()
    { Assert.False(Present(new ProfileStore()).Connection.Enabled); Assert.True(Present(new ProfileStore()).CanSelect); }
    [Fact] public void ProfileRenameOrSelectionDoesNotRequireAnotherServicePoll()
    {
        var store = Store(); var first = Present(store);
        store.Profiles[0].Name = "Новое имя"; store.SelectedSlot = 2;
        var second = Present(store);
        Assert.Equal("Новое имя", second.Profiles[0].Label); Assert.True(second.Profiles[2].Selected);
        Assert.NotEqual(first.Profiles[0].Label, second.Profiles[0].Label);
    }
    [Theory]
    [InlineData("disconnected", TrayIndicator.Stopped)]
    [InlineData("trusted_network", TrayIndicator.Stopped)]
    [InlineData("vpn_ready", TrayIndicator.Vpn)]
    [InlineData("proxy_ready", TrayIndicator.Proxy)]
    [InlineData("connecting", TrayIndicator.Connecting)]
    [InlineData("waiting_network", TrayIndicator.Attention)]
    [InlineData("checking_hashes", TrayIndicator.Connecting)]
    [InlineData("user_interaction_required", TrayIndicator.Attention)]
    [InlineData("error", TrayIndicator.Error)]
    public void IconIndicatesActualRuntimeRatherThanSelectedProfileMode(string state, TrayIndicator expected)
    {
        var view = Present(state: state);
        Assert.Equal(expected, view.Indicator);
        Assert.Equal(TrayIndicator.Error, Present(state: state, available: false).Indicator);
    }
    [Fact] public void PendingAndStoppingAreNotShownAsConnected()
    {
        var pending = Present(pending: true);
        Assert.Equal(TrayIndicator.Connecting, pending.Indicator);
        Assert.Contains("Подключаемся…", pending.Tooltip);
        var stopping = Present(state: "vpn_ready", stopping: true);
        Assert.Equal(TrayIndicator.Connecting, stopping.Indicator);
        Assert.Contains("Останавливаем подключение…", stopping.Tooltip);
    }
    [Theory]
    [InlineData("preparing", "checking_network", false, true, "Проверяем сеть раздачи…", TrayIndicator.Connecting)]
    [InlineData("preparing", "stopping_hotspot", false, true, "Останавливаем раздачу VPN…", TrayIndicator.Connecting)]
    [InlineData("ready", "", false, false, "Хот-спот · ожидаем канал VPN", TrayIndicator.Connecting)]
    [InlineData("ready", "", false, true, "VPN для устройств хот-спота", TrayIndicator.Vpn)]
    [InlineData("ready", "", true, true, "VPN компьютера и хот-спота", TrayIndicator.Vpn)]
    [InlineData("paused", "", false, true, "VPN подключён · раздача приостановлена", TrayIndicator.Attention)]
    [InlineData("error", "", false, true, "VPN подключён · раздача требует внимания", TrayIndicator.Attention)]
    public void TrayTooltipReflectsSharingState(string state, string code, bool includesHost, bool transport,
        string caption, TrayIndicator indicator)
    {
        var snapshot = Snapshot("vpn_ready") with
        {
            Sharing = new(Guid.NewGuid(), state, VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1", code, includesHost),
            Workers = transport ? new(1, 10, 1, 1, 1, 21, "reported") : null,
            TransportPath = transport ? "udp" : ""
        };
        var view = TrayPresentation.Create(Store(), snapshot, true, true, false, false, false);
        Assert.Equal(caption, view.State);
        Assert.Contains(caption, view.Tooltip);
        Assert.Equal(indicator, view.Indicator);
    }

    [Fact]
    public void TooltipShowsTheLiveHotspotCountOnlyWhileSharingIsReady()
    {
        var snapshot = Snapshot("vpn_ready") with
        {
            Sharing = new(Guid.NewGuid(), "ready", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1"),
            Workers = new(1, 10, 1, 1, 1, 21, "reported"),
            TransportPath = "udp"
        };
        TrayPresentation PresentCount(ServiceSnapshot runtime, uint count, uint? maximum, bool stopping = false) =>
            TrayPresentation.Create(Store(), runtime, true, true, false, false, stopping, hotspotClientCount: count, hotspotClientMaximum: maximum);
        Assert.Contains("VPN для устройств хот-спота · 2 из 8 устройств", PresentCount(snapshot, 2, 8).Tooltip);
        Assert.Contains("0 из 8 устройств", PresentCount(snapshot, 0, 8).Tooltip);
        Assert.Contains("Устройств: 2", PresentCount(snapshot, 2, null).Tooltip);
        var paused = snapshot with { Sharing = snapshot.Sharing! with { State = "paused" } };
        Assert.DoesNotContain("из 8", PresentCount(paused, 2, 8).Tooltip);
        Assert.DoesNotContain("из 8", PresentCount(snapshot, 2, 8, stopping: true).Tooltip);
    }

    [Fact] public void AStoppedConnectionDoesNotKeepItsPreviousTrafficWarning()
    {
        var warning = Snapshot("vpn_ready") with { TrafficStatus = "quota_exhausted" };
        Assert.Equal(TrayIndicator.Attention, TrayPresentation.Create(Store(), warning, true, true, false, false, false).Indicator);
        Assert.Equal(TrayIndicator.Stopped, TrayPresentation.Create(Store(), warning with { State = "disconnected" }, true, true, false, false, false).Indicator);
    }

    [Theory]
    [InlineData("preparing", "checking_network", "Отменить подключение", true)]
    [InlineData("preparing", "stopping_hotspot", "Отключаемся…", false)]
    [InlineData("ready", "", "Отключить", true)]
    [InlineData("error", "sharing_windows_failed", "Отключить", true)]
    [InlineData("paused", "", "Отключить", true)]
    public void SharingFailureDoesNotOfferToRestartTheWorkingVpn(string state, string code, string label, bool enabled)
    {
        var runtime = Snapshot("vpn_ready") with { Sharing = new(Guid.NewGuid(), state, VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1", code) };
        var view = TrayPresentation.Create(Store(), runtime, true, true, false, false, false);
        Assert.Equal(label, view.Connection.Label); Assert.Equal(enabled, view.Connection.Enabled);
    }

    [Fact]
    public void MissingServiceStateAndOtherUserExplainWhyTheActionIsDisabled()
    {
        var unknown = TrayPresentation.Create(Store(), null, true, true, false, false, false);
        Assert.False(unknown.Connection.Enabled); Assert.Equal("Проверяем…", unknown.Connection.Label);
        var other = Present(state: "other_user_active");
        Assert.False(other.Connection.Enabled); Assert.Equal("Подключение занято", other.Connection.Label);
        Assert.Contains(StatusText.Error("other_windows_user"), other.Connection.Help);
        Assert.False(TrayPresentation.Create(Store(), Snapshot("vpn_ready"), true, true, false, false, false, modal: true).Connection.Enabled);
    }

    [Fact]
    public void CaptchaDoesNotReplaceTheStopActionOrOfferAnExpiredPrompt()
    {
        var runtime = Snapshot("user_interaction_required") with { PendingCaptchas = 1 };
        var current = TrayPresentation.Create(Store(), runtime, true, true, false, false, false);
        Assert.True(current.CanOpenCaptcha); Assert.Equal("Отключить", current.Connection.Label);
        Assert.False(TrayPresentation.Create(Store(), runtime, true, true, true, false, false).CanOpenCaptcha);
        Assert.False(TrayPresentation.Create(Store(), runtime, true, true, false, false, false, modal: true).CanOpenCaptcha);
        Assert.False(Present(state: "user_interaction_required").CanOpenCaptcha);
    }

    [Fact]
    public void OpenMenuCannotTurnConnectIntoStopOrStopAReplacementSession()
    {
        var connect = Present().Connection;
        var ready = Present(state: "vpn_ready").Connection;
        Assert.True(connect.CanExecute(Present(state: "error").Connection));
        Assert.False(connect.CanExecute(ready)); Assert.False(ready.CanExecute(connect));
        Assert.False(Present(state: "connecting").Connection.CanExecute(ready));
        Assert.False(ready.CanExecute(Present(state: "checking_hashes").Connection));
        Assert.False(ready.CanExecute(ready with { Generation = ready.Generation + 1 }));
        Assert.False(ready.CanExecute(ready with { InstanceId = Guid.NewGuid() }));
        Assert.False(ready.CanExecute(ready with { Slot = 1 }));
        Assert.False(ready.CanExecute(ready with { Enabled = false }));
        Assert.False(ready.CanExecute(null));
        var store = Store(); store.SelectedSlot = 1;
        Assert.False(connect.CanExecute(Present(store).Connection));
        Assert.True(ready.CanExecute(Present(store, state: "vpn_ready").Connection));
    }
}

using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionPresentationTests
{
    [Theory]
    [InlineData("disconnected", "Подключить", false)]
    [InlineData("error", "Повторить", false)]
    [InlineData("hash_check_complete", "Подключить", false)]
    [InlineData("vpn_ready", "Отключить", true)]
    [InlineData("proxy_ready", "Отключить", true)]
    [InlineData("connecting", "Отменить", true)]
    [InlineData("checking_hashes", "Остановить проверку", true)]
    [InlineData("user_interaction_required", "Подключить", false)]
    [InlineData("waiting_network", "Отключить", true)]
    public void ActionMatchesRuntimeRatherThanLastClick(string state, string label, bool stop)
    { Assert.Equal(label, ConnectionPresentation.Action(state)); Assert.Equal(stop, ConnectionPresentation.CanStop(state)); }

    [Fact]
    public void SetupReportsNextMissingFieldAndManagedHashesHaveTheirOwnPath()
    {
        var p = new Profile(); Assert.Contains("адрес", ConnectionPresentation.Missing(p));
        p.Connection.Host = "vpn.example"; Assert.Contains("пароль", ConnectionPresentation.Missing(p));
        p.Connection.Password = "example-only"; Assert.Contains("VK-хеши", ConnectionPresentation.Missing(p));
        p.Managed = true; Assert.Contains("Доступ и хеши", ConnectionPresentation.Missing(p));
        Assert.Empty(ConnectionPresentation.Missing(p, requireHashes: false));
    }

    [Fact]
    public void FailureKeepsRelevantErrorEvenWhenCleanupAppendsInfoAndProtectsUrls()
    {
        var state = new ServiceSnapshot("error", 0, 4, "vpn", "Ethernet",
            [new(1, "error", "Ошибка настройки VPN: DNS", 1), new(2, "info", "Транспорт завершён", 1)]);
        Assert.Contains("DNS", ConnectionPresentation.Summary(state));
        state = state with { Logs = [new(3, "error", "Не удалось открыть https://example.org?token=sensitive", 1)] };
        Assert.DoesNotContain("sensitive", ConnectionPresentation.Failure(state));
        Assert.DoesNotContain("https://", ConnectionPresentation.Failure(state));
    }

    [Fact]
    public void MobileReadinessSeparatesDhcpFromUpstreamTransport()
    {
        var state = new ServiceSnapshot("vpn_ready", 0, 1, "vpn", "Ethernet", [],
            Sharing: new(Guid.NewGuid(), "ready", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1", ""));
        Assert.True(ConnectionPresentation.MobileWaitingForTransport(state));
        Assert.Contains("ожидает", ConnectionPresentation.Summary(state));
        state = state with { Workers = new(1, 10, 1, 1, 1, 21, "reported"), TransportPath = "udp" };
        Assert.False(ConnectionPresentation.MobileWaitingForTransport(state));
        Assert.Contains("хот-спота", ConnectionPresentation.Summary(state));
    }

    [Theory]
    [InlineData("vpn_ready", "ready", true, "192.168.137.1", true)]
    [InlineData("vpn_ready", "ready", true, "", false)]
    [InlineData("vpn_ready", "ready", false, "192.168.137.1", false)]
    [InlineData("connecting", "preparing", true, "192.168.137.1", false)]
    [InlineData("vpn_ready", "preparing", true, "192.168.137.1", false)]
    [InlineData("vpn_ready", "paused", true, "192.168.137.1", false)]
    [InlineData("error", "ready", true, "192.168.137.1", false)]
    public void WifiCredentialsInConnectionCardRequireAnActiveHotspot(string runtime, string sharing, bool mobile, string address, bool visible)
    {
        var state = new ServiceSnapshot(runtime, 0, 1, "vpn", "Wi-Fi", [],
            Sharing: new(Guid.NewGuid(), sharing, mobile ? VpnSharingPolicy.MobileHotspot : Guid.NewGuid().ToString(), "Сеть раздачи", address));
        Assert.Equal(visible, ConnectionPresentation.CanShowHotspotCredentials(state));
        // A client can join an active hotspot even while the VPN transport reconnects.
        Assert.Equal(visible, ConnectionPresentation.CanShowHotspotCredentials(state with
        { Workers = new(1, 10, 1, 1, 1, 21, "reported"), TransportPath = "udp" }));
        Assert.False(ConnectionPresentation.CanShowHotspotCredentials(state with { Sharing = null }));
    }

    [Fact]
    public void ReadyProxyDoesNotClaimSystemVpnOrVerifiedInternet()
    {
        var state = new ServiceSnapshot("proxy_ready", 0, 1, "auto", "Ethernet", [], ProxyPort: 1080);
        Assert.Contains("127.0.0.1:1080", ConnectionPresentation.Summary(state));
        Assert.Contains("VPN TARVIS выключен", ConnectionPresentation.Summary(state));
        Assert.False(ConnectionPresentation.InProgress(state.State));
    }

    [Theory]
    [InlineData("lan")] [InlineData("both")]
    public void Missing_proxy_network_does_not_claim_that_the_whole_computer_is_offline(string access)
    {
        var state = new ServiceSnapshot("waiting_network", 0, 1, "auto", "Ethernet", [], ProxyAccess: access);
        Assert.Contains("сеть прокси", ConnectionPresentation.Summary(state));
        Assert.DoesNotContain("Нет доступной физической сети", ConnectionPresentation.Summary(state));
    }

    [Fact]
    public void CurrentTimeoutTakesPriorityOverAnOlderErrorAndCleanup()
    {
        var state = new ServiceSnapshot("error", 0, 8, "vpn", "Ethernet",
            [new(1, "error", "Старая ошибка DNS", 1), new(2, "warning", "Время проверки хешей истекло", 1),
             new(3, "info", "Транспорт завершён", 1)]);
        string message = ConnectionPresentation.Failure(state);
        Assert.Contains("Время проверки хешей истекло", message);
        Assert.DoesNotContain("DNS", message);
    }

    [Fact]
    public void KnownSharingPolicyFailureDoesNotPresentGenericDotnetHresultAsWindowsError()
    {
        var state = new ServiceSnapshot("error", 0, 4, "vpn", "Ethernet",
            [new(1, "warning", "Fixture HRESULT 0x80131500.", 1) { Code = "sharing_hotspot_running" }]);
        string message = ConnectionPresentation.Failure(state);
        Assert.Contains("Выключите", message);
        Assert.Contains("TARVIS запустит", message);
        Assert.DoesNotContain("HRESULT", message);
        Assert.Contains("0x80131500", ConnectionPresentation.Failure(state with
        { Logs = [new(1, "warning", "Unknown HRESULT 0x80131500.", 1)] }));
    }

    [Theory]
    [InlineData("waiting_vpn", "Ожидаем", "Подключаемся…", "Настраиваем раздачу…")]
    [InlineData("switching_hotspot", "Переключаем", "Подключаемся…", "Настраиваем раздачу…")]
    [InlineData("starting_hotspot", "Запускаем", "Подключаемся…", "Настраиваем раздачу…")]
    [InlineData("checking_network", "Проверяем", "Подключаемся…", "Настраиваем раздачу…")]
    [InlineData("checking_host", "Проверяем интернет компьютера", "Подключаемся…", "Настраиваем раздачу…")]
    [InlineData("stopping_hotspot", "Останавливаем", "Отключаемся…", "Отключаемся…")]
    public void BackgroundSharingPhasesAreVisibleBeforeReadinessAndDoNotSurviveDisconnect(
        string phase, string caption, string connectingHeader, string vpnReadyHeader)
    {
        var state = new ServiceSnapshot("vpn_ready", 0, 1, "vpn", "Ethernet", [],
            Sharing: new(Guid.NewGuid(), "preparing", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "", phase));
        Assert.True(ConnectionPresentation.PreparingSharing(state));
        Assert.StartsWith(caption, ConnectionPresentation.StateLabel(state));
        Assert.StartsWith(caption, ConnectionPresentation.Summary(state));
        Assert.Equal(vpnReadyHeader, ConnectionPresentation.HeaderStateLabel(state));
        Assert.Equal(connectingHeader, ConnectionPresentation.HeaderStateLabel(state with { State = "connecting" }));
        Assert.False(ConnectionPresentation.PreparingSharing(state with { State = "disconnected" }));
        Assert.Equal("Отключить", ConnectionPresentation.RuntimeAction(state));
        var ready = state with { Sharing = state.Sharing! with { State = "ready", Code = "" } };
        Assert.False(ConnectionPresentation.PreparingSharing(ready));
        Assert.Equal("Хот-спот · ожидаем канал VPN", ConnectionPresentation.StateLabel(ready));
        var live = ready with { Workers = new(1, 10, 1, 1, 1, 21, "reported"), TransportPath = "udp" };
        Assert.Equal("VPN для устройств хот-спота", ConnectionPresentation.StateLabel(live));
        var both = live with { Sharing = live.Sharing! with { IncludesHost = true } };
        Assert.Equal("VPN компьютера и хот-спота", ConnectionPresentation.StateLabel(both));
        Assert.Equal(ConnectionPresentation.StateLabel(both), ConnectionPresentation.HeaderStateLabel(both));
        Assert.Contains("Компьютер подключён по правилам профиля", ConnectionPresentation.Summary(both));
        Assert.Empty(VpnSharingPolicy.Progress(ready.Sharing));
    }
}

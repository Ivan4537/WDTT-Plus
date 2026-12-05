using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionHeaderPresentationTests
{
    private static ServiceSnapshot State(string code) => new(code, 0, 1, "vpn", "Ethernet", []);

    [Fact]
    public void AnUnreachableServiceCannotLookConnectedBecauseOfAnOldSnapshot()
    {
        var value = ConnectionHeaderPresentation.Create(State("vpn_ready"), available: false);
        Assert.Equal(ConnectionHeaderTone.Error, value.Tone);
        Assert.DoesNotContain("подключён", value.Label);
    }

    [Fact]
    public void PendingStartAndStopOverrideThePreviousRuntimeState()
    {
        Assert.Equal("Подключаемся…", ConnectionHeaderPresentation.Create(State("disconnected"), connecting: true).Label);
        Assert.Equal("Отключаемся…", ConnectionHeaderPresentation.Create(State("vpn_ready"), stopping: true).Label);
    }

    [Theory]
    [InlineData(false, "VPN · только устройства")]
    [InlineData(true, "VPN · компьютер и устройства")]
    public void SharingScopeComesFromTheRunningService(bool includesHost, string label)
    {
        var state = State("vpn_ready") with
        {
            Sharing = new(Guid.NewGuid(), "ready", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1", IncludesHost: includesHost),
            Workers = new(1, 10, 1, 1, 1, 21, "reported"), TransportPath = "udp"
        };
        Assert.Equal(new(label, ConnectionHeaderTone.Ready), ConnectionHeaderPresentation.Create(state));
    }

    [Fact]
    public void AHotspotWithoutAConfirmedTransportIsNotShownAsReady()
    {
        var state = State("vpn_ready") with { Sharing = new(Guid.NewGuid(), "ready", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "192.168.137.1") };
        Assert.Equal(ConnectionHeaderTone.Attention, ConnectionHeaderPresentation.Create(state).Tone);
        Assert.Contains("ожидаем", ConnectionHeaderPresentation.Create(state).Label);
    }

    [Fact]
    public void FailedSharingDoesNotHideTheActiveComputerVpn()
    {
        var state = State("vpn_ready") with { Sharing = new(Guid.NewGuid(), "error", "network", "Ethernet", "", "sharing_windows_failed") };
        Assert.Equal(new("VPN · раздача не готова", ConnectionHeaderTone.Attention), ConnectionHeaderPresentation.Create(state));
    }

    [Fact]
    public void PausedSharingIsNotPresentedAsAReadyVpnForTheComputer()
    {
        var state = State("vpn_ready") with { Sharing = new(Guid.NewGuid(), "paused", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "") };
        Assert.Equal(new("VPN · раздача на паузе", ConnectionHeaderTone.Attention), ConnectionHeaderPresentation.Create(state));
    }

    [Fact]
    public void PreparingSharingIsProgressRatherThanAReadyVpnBadge()
    {
        var state = State("vpn_ready") with { Sharing = new(Guid.NewGuid(), "preparing", VpnSharingPolicy.MobileHotspot, "Wi-Fi", "", "starting_hotspot") };
        Assert.Equal(new("Настраиваем раздачу…", ConnectionHeaderTone.Progress), ConnectionHeaderPresentation.Create(state));
    }

    [Theory]
    [InlineData("disconnected", ConnectionHeaderTone.Neutral)]
    [InlineData("error", ConnectionHeaderTone.Error)]
    [InlineData("vpn_conflict", ConnectionHeaderTone.Error)]
    [InlineData("waiting_network", ConnectionHeaderTone.Attention)]
    [InlineData("trusted_network", ConnectionHeaderTone.Attention)]
    [InlineData("trusted_resume_required", ConnectionHeaderTone.Attention)]
    [InlineData("other_user_active", ConnectionHeaderTone.Attention)]
    [InlineData("checking_hashes", ConnectionHeaderTone.Progress)]
    [InlineData("proxy_ready", ConnectionHeaderTone.Ready)]
    public void ConnectionPhasesHaveAnExplicitToneAndALabel(string code, ConnectionHeaderTone tone)
    {
        var value = ConnectionHeaderPresentation.Create(State(code));
        Assert.Equal(tone, value.Tone); Assert.NotEmpty(value.Label);
    }

    [Fact]
    public void CaptchaIsAnActionRequiredStateRatherThanAConnectionFailure()
    {
        var value = ConnectionHeaderPresentation.Create(State("user_interaction_required") with { PendingCaptchas = 1 });
        Assert.Equal(new("Нужна CAPTCHA", ConnectionHeaderTone.Attention), value);
    }

    [Theory]
    [InlineData("device", "Прокси готов")]
    [InlineData("lan", "Прокси · устройства")]
    [InlineData("both", "Прокси · компьютер и сеть")]
    public void ProxyScopeUsesTheActualListeners(string access, string label)
        => Assert.Equal(label, ConnectionHeaderPresentation.Create(State("proxy_ready") with { ProxyAccess = access }).Label);
}

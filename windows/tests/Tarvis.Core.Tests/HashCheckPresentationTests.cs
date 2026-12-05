using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class HashCheckPresentationTests
{
    private static ServiceSnapshot Snapshot(string state, int pending = 0) => new(state, 0, 5, "vpn", "Ethernet", [],
        HashChecks: [new(1, "captcha"), new(2, "cancelled")], PendingCaptchas: pending);

    [Theory]
    [InlineData("disconnected", true)] [InlineData("error", true)]
    [InlineData("hash_check_complete", true)] [InlineData("user_interaction_required", true)]
    [InlineData("vpn_ready", false)] [InlineData("proxy_ready", false)]
    [InlineData("connecting", false)] [InlineData("checking_hashes", false)]
    [InlineData("waiting_network", false)] [InlineData("suspended", false)]
    public void HashCheckRequiresAnIdleTransport(string state, bool available) =>
        Assert.Equal(available, HashCheckPresentation.CanStart(Snapshot(state)));

    [Fact]
    public void NoServiceAndPendingCaptchaCannotStartAnotherCheck()
    {
        Assert.False(HashCheckPresentation.CanStart(null));
        Assert.False(HashCheckPresentation.CanStart(Snapshot("user_interaction_required", 1)));
    }

    [Fact]
    public void UnavailableCaptchaHasNoOpenButtonAndNoFakeDisconnect()
    {
        var state = Snapshot("user_interaction_required");
        Assert.False(ConnectionPresentation.CanStopRuntime(state));
        Assert.Equal("Подключить", ConnectionPresentation.RuntimeAction(state));
        Assert.Contains("Запрос проверки уже закрыт", ConnectionPresentation.Summary(state));
        foreach (bool managed in new[] { false, true })
            Assert.NotEqual("captcha", ConnectionCorrections.Runtime("ok", state, null, managed).Section);
    }

    [Fact]
    public void ARealPendingCaptchaHasAnOpenActionAndDoesNotAskForReconnection()
    {
        var state = Snapshot("checking_hashes", 1);
        Assert.True(ConnectionPresentation.CanStopRuntime(state));
        Assert.Equal("Остановить проверку", ConnectionPresentation.RuntimeAction(state));
        Assert.Equal("captcha", ConnectionCorrections.Runtime("ok", state, null, false).Section);
        Assert.Contains("продолжится", ConnectionPresentation.Summary(state));
        Assert.DoesNotContain("повторите подключение", ConnectionPresentation.Summary(state));
    }

    [Fact]
    public void AHashCheckInNetworkWaitStillStopsTheCheckRatherThanAVpn()
    {
        Assert.Equal("Остановить проверку", ConnectionPresentation.RuntimeAction(Snapshot("waiting_network")));
        var state = Snapshot("vpn_ready") with { HashChecks = null };
        Assert.Equal("Отключить", ConnectionPresentation.RuntimeAction(state));
        Assert.Contains("отключите VPN", HashCheckPresentation.Availability(state));
    }

    [Fact]
    public void BusyHashCheckDoesNotShowHttpsAdvice()
    {
        var notice = new ConnectionNoticeState().Update(Snapshot("vpn_ready"), false, "hash_check_busy")!;
        Assert.Contains("VK-хешей", notice.Text); Assert.DoesNotContain("HTTPS", notice.Text);
        Assert.DoesNotContain("HTTPS", StatusText.Error("runtime_busy"));
    }

    [Fact]
    public void ACompletedCaptchaChangesTheNoticeWithoutReopeningItsButton()
    {
        var notices = new ConnectionNoticeState();
        var pending = Snapshot("checking_hashes", 1);
        Assert.Equal("warning", notices.Update(pending)!.Level);
        Assert.Null(notices.Update(pending));
        var stopped = pending with { State = "user_interaction_required", PendingCaptchas = 0 };
        Assert.Contains("Запрос проверки уже закрыт", notices.Update(stopped)!.Text);
        Assert.NotEqual("captcha", ConnectionCorrections.Runtime("ok", stopped, null, false).Section);
    }
}

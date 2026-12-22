using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionNoticeStateTests
{
    private static ServiceSnapshot Snapshot(string state, long generation = 1) => new(state, 0, generation, "vpn", "Ethernet", []);

    [Theory]
    [InlineData("disconnected")]
    [InlineData("vpn_ready")]
    [InlineData("error")]
    public void RejectedSharingStartSurvivesHealthyPollingUntilAnotherAttempt(string state)
    {
        var notices = new ConnectionNoticeState();
        var before = Snapshot(state);
        notices.Begin("Запускаем подключение…", before);
        var warning = notices.Update(before, false, "sharing_other_network")!;
        Assert.Contains("раздач", warning.Text); Assert.Equal("sharing_other_network", warning.Code);
        for (int i = 0; i < 10; i++) Assert.Null(notices.Update(before));
        notices.Release(); Assert.Null(notices.Update(before));
        notices.Begin("Запускаем подключение…", before);
        Assert.Empty(notices.Update(Snapshot("vpn_ready", 2))!.Text);
    }

    [Fact]
    public void SharingFailureOnAWorkingPcVpnKeepsItsWarningAndCorrection()
    {
        var notices = new ConnectionNoticeState();
        var failed = Snapshot("vpn_ready") with { Sharing = new(Guid.NewGuid(), "error", Guid.NewGuid().ToString("D"), "Fixture", "192.168.137.1", "sharing_failed") };
        var warning = notices.Update(failed)!;
        Assert.Equal("warning", warning.Level); Assert.Equal("sharing_failed", warning.Code);
        Assert.Equal("Подключение", ConnectionCorrections.Runtime(warning.Code, failed, null, false).Section);
        Assert.Null(notices.Update(failed));
        notices.Release(); Assert.Null(notices.Update(failed));
        Assert.Null(notices.Update(failed with { Sharing = failed.Sharing! with { State = "ready", Code = "" } }));
    }

    [Fact]
    public void SharingWarningDoesNotHideFailureOfThePcVpn()
    {
        var failed = Snapshot("error") with
        {
            Logs = [new(1, "error", "Ошибка DNS", 1)],
            Sharing = new(Guid.NewGuid(), "error", Guid.NewGuid().ToString("D"), "Fixture", "192.168.137.1", "sharing_failed")
        };
        var warning = new ConnectionNoticeState().Update(failed)!;
        Assert.Equal("error", warning.Level); Assert.Contains("DNS", warning.Text);
    }

    [Theory]
    [InlineData("proxy_firewall")]
    [InlineData("proxy_firewall_policy")]
    [InlineData("proxy_network_unavailable")]
    public void FailedPreflightReportsSpecificReasonEvenAfterGenericRuntimeCleanup(string code)
    {
        var failed = Snapshot("error") with { Logs = [new(1, "error", "Не удалось запустить транспорт", 1)] };
        var notice = new ConnectionNoticeState().Update(failed, ok: false, code: code)!;
        Assert.Equal(StatusText.Error(code), notice.Text);
        Assert.Equal("error", notice.Level);
    }

    [Theory]
    [InlineData("proxy_firewall")]
    [InlineData("proxy_firewall_policy")]
    public void FirewallRecoveryActionSurvivesStatusPolling(string code)
    {
        var journal = new ConnectionJournal();
        journal.Add(StatusText.Error(code), "error", stateChange: true, slot: 0, code: code);
        var failed = Snapshot("error") with { Logs = journal.Snapshot() };
        Assert.Equal("proxy_firewall", ConnectionCorrections.Runtime("error", failed, null, false).Section);
        Assert.Equal(StatusText.Error(code), new ConnectionNoticeState().Update(failed)!.Text);
    }

    [Theory]
    [InlineData("vpn_ready")]
    [InlineData("proxy_ready")]
    [InlineData("disconnected")]
    [InlineData("hash_check_complete")]
    public void ProgressNoticeClosesOnCompletionAndDoesNotReopen(string completed)
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…");
        Assert.NotEmpty(notices.Update(Snapshot("connecting"))!.Text);
        Assert.Empty(notices.Update(Snapshot(completed))!.Text);
        Assert.Null(notices.Update(Snapshot(completed)));
    }

    [Theory]
    [InlineData("disconnected")]
    [InlineData("error")]
    [InlineData("vpn_ready")]
    public void PollDuringStartDoesNotReplacePreparationWithPreviousConnection(string previous)
    {
        var before = Snapshot(previous);
        var notices = new ConnectionNoticeState(); notices.Begin("Проверяем доступ профиля…", before);
        Assert.Null(notices.Update(before, requestPending: true));
        // The start reply uses the latest accepted runtime; a poll can already
        // have observed readiness before that reply is delivered.
        Assert.Empty(notices.Update(Snapshot("vpn_ready", 2))!.Text);
    }

    [Fact]
    public void NewGenerationReadinessClosesNoticeEvenBeforeStartRpcReturns()
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…", Snapshot("disconnected"));
        var ready = Snapshot("vpn_ready", 2);
        Assert.Empty(notices.Update(ready, requestPending: true)!.Text);
        // The caller uses this accepted snapshot for a late start reply.
        Assert.Null(notices.Update(ready));
    }

    [Fact]
    public void SaveOrImportMessageIsNotClearedOrReplacedByHealthyPolling()
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…");
        notices.Update(Snapshot("connecting"));
        notices.Release();
        Assert.Null(notices.Update(Snapshot("waiting_network")));
        Assert.Null(notices.Update(Snapshot("vpn_ready")));
    }

    [Fact]
    public void DismissedProgressDoesNotReappearOnNetworkTransitions()
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…");
        notices.Update(Snapshot("connecting")); notices.Release();
        Assert.Null(notices.Update(Snapshot("waiting_network")));
        Assert.Null(notices.Update(Snapshot("connecting")));
        Assert.Null(notices.Update(Snapshot("vpn_ready")));
    }

    [Fact]
    public void ErrorStaysDismissedButNewAttemptCanReportItsOwnFailure()
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…");
        var failed = Snapshot("error") with { Logs = [new(1, "error", "Ошибка DNS", 1)] };
        var update = notices.Update(failed)!;
        Assert.Equal("error", update.Level); Assert.Contains("DNS", update.Text);
        notices.Release(); Assert.Null(notices.Update(failed));
        Assert.NotNull(notices.Update(failed with { Generation = 2 }));
        Assert.Empty(notices.Update(Snapshot("vpn_ready", 2))!.Text);
    }

    [Fact]
    public void ActiveProgressTracksWaitingAndCaptchaWithoutClaimingReadiness()
    {
        var notices = new ConnectionNoticeState(); notices.Begin("Запускаем подключение…");
        Assert.Contains("подключения к провайдеру", notices.Update(Snapshot("waiting_network"))!.Text);
        var challenge = notices.Update(Snapshot("user_interaction_required"))!;
        Assert.Equal("warning", challenge.Level); Assert.Contains("CAPTCHA", challenge.Text);
        Assert.Empty(notices.Update(Snapshot("vpn_ready"))!.Text);
    }
}

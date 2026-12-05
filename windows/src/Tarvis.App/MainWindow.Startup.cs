using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private CancellationTokenSource? automaticStartupCancellation;
    private bool automaticStartupQueued, automaticStartupCancelledByUser;
    private AutomaticStartupResult? pendingStartupNotification;

    private void EnsureTray()
    {
        if (tray != null || closing) return;
        tray = TrayIcon.TryCreate(this, () => WindowAttention.Show(this),
            action => _ = RunTrayActionAsync(() => ExecuteTrayConnectionAsync(action), canCancel: action.Intent != TrayConnectionIntent.Connect),
            slot => _ = RunTrayActionAsync(() => RunAsync(() => SelectSlotAsync(slot, reconnectIfActive: true), "Переключить профиль")), () => _ = ExitAsync(),
            placement => { WindowAttention.Show(this); _ = RunAsync(() => OpenOptionalActionAsync(placement), "Открыть действие сервиса"); },
            placement => IconGlyph(placement == "tunnel" ? "Импорт и экспорт" : "Дополнительное действие"),
            () => _ = RunTrayActionAsync(async () => { await RevealForInteractionAsync(); await RunAsync(OpenCaptchaAsync, "Открыть CAPTCHA"); }));
    }
    private bool notifyTrayProblems;
    private string lastTrayProblem = "";
    private async Task RunTrayActionAsync(Func<Task> action, bool canCancel = false)
    {
        if (closing || exitPending || activeDialog != null || busy && !canCancel) return;
        if (!WindowAttention.IsDisplayed(this)) { notifyTrayProblems = true; lastTrayProblem = ""; }
        try { await action(); }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Действие в трее", "Подключение", snapshot?.Slot ?? profiles.SelectedSlot, "error"));
            notice.Text = "Не удалось выполнить действие подключения из трея. Откройте TARVIS и проверьте состояние подключения.";
            if (notification != null) notification.Severity = InfoBarSeverity.Error;
        }
        finally { NotifyTrayProblem(); }
    }
    private async Task ExecuteTrayConnectionAsync(TrayConnectionAction action)
    {
        if (action.Intent == TrayConnectionIntent.Cancel && connectionRequestInFlight && action.CanExecute(CurrentTrayPresentation().Connection))
        { await RunDisconnectAsync(); return; }
        // Re-read after the native menu closes. Its command is an explicit
        // intent, never a toggle against a possibly newer connection state.
        var reply = await client.CallAsync(new());
        if (closing || exitPending) return;
        Update(reply);
        if (!action.CanExecute(CurrentTrayPresentation().Connection)) return;
        if (action.Intent != TrayConnectionIntent.Connect) { await RunDisconnectAsync(); return; }
        CancelAutomaticStartup();
        // A managed profile may need setup rather than a normal connection.
        // Only that interactive path needs a foreground window.
        if (profiles.Profiles[profiles.SelectedSlot].Managed && ManagedSetupLabel() != "Подключить")
        {
            await RevealForInteractionAsync();
            await RunAsync(() => managedNextAction?.Invoke() ?? Task.CompletedTask, "Подготовить готовый профиль");
        }
        else await RunAsync(() => ConnectAsync(new(action.InstanceId, action.Generation)), "Подключить");
    }
    private void NotifyTrayProblem()
    {
        if (!notifyTrayProblems || closing || WindowAttention.IsDisplayed(this) ||
            notification?.Severity is not (InfoBarSeverity.Error or InfoBarSeverity.Warning) ||
            string.IsNullOrWhiteSpace(notice.Text) || lastTrayProblem == notice.Text) return;
        if (tray?.NotifyConnectionProblem(notice.Text) == true) lastTrayProblem = notice.Text;
    }
    private async Task RevealForInteractionAsync()
    {
        if (WindowAttention.IsDisplayed(this) && ((FrameworkElement)Content).XamlRoot != null) return;
        WindowAttention.Show(this);
        // The first explicit opening after logon needs a layout before a
        // ContentDialog can use its XamlRoot.
        for (int attempt = 0; ((FrameworkElement)Content).XamlRoot == null && attempt < 100; attempt++)
        {
            if (closing) throw new OperationCanceledException();
            await Task.Delay(30);
        }
    }
    private void RefreshTray()
    {
        if (tray == null) return;
        tray.Update(CurrentTrayPresentation());
    }
    private TrayPresentation CurrentTrayPresentation()
    {
        var clients = hotspotClientLease == ActiveHotspotClientLease() ? hotspotClientSample : null;
        return TrayPresentation.Create(profiles, snapshot, uiServiceAvailable,
            vaultAvailable, busy || exitPending, connectionRequestInFlight, stoppingConnection || exitPending, optionalActions,
            activeDialog != null, serviceAccessCode, clients?.Count, clients?.Maximum);
    }
    internal void StartInBackground()
    {
        // Native handles and the dispatcher already exist. Activating and then
        // hiding the window can race with WinUI's queued activation/maximization
        // and expose the window at logon. Keep it hidden until a user opens it.
        AppWindow.Hide();
        EnsureTray();
        RefreshUiState();
        QueueAutomaticStartup();
    }
    private void QueueAutomaticStartup()
    {
        if (automaticStartupQueued) return;
        automaticStartupQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () => await RunAutomaticStartupAsync());
    }
    private void CancelAutomaticStartup()
    {
        automaticStartupCancelledByUser = true;
        pendingStartupNotification = null;
        automaticStartupCancellation?.Cancel();
    }
    private async Task RunAutomaticStartupAsync()
    {
        if (closing || exitPending || automaticStartupCancelledByUser) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        automaticStartupCancellation = cancellation;
        connectionRequestInFlight = true; connectionCancellation = cancellation; RefreshUiState();
        int slot = profiles.SelectedSlot;
        bool waitingForNetwork = false;
        try
        {
            if (!StartupRegistration.Enabled || !startupPreferencesAvailable) return;
            var preferences = startupPreferencesStore!.Load();
            var saved = vault.Load();
            int? target = preferences.Target(saved);
            // A shutdown receipt is one-shot, even if this process is interrupted.
            if (preferences.Resume != null)
            {
                startupPreferences = preferences with { Resume = null };
                startupPreferencesStore.Save(startupPreferences);
            }
            if (target == null) return;
            slot = target.Value;
            saved = StartupPreferences.AtSlot(saved, slot);
            string problem = AutomaticStartupProfile.Problem(saved);
            if (problem.Length > 0) { StartupNotice(new(false, "profile_incomplete", problem), slot); return; }
            if (!preferences.MatchesResume(saved, slot))
            { StartupNotice(new(false, "profile_changed", "Сохранённый профиль изменился после завершения Windows. Откройте TARVIS и подключитесь вручную."), slot); return; }
            string identity = AutomaticStartupProfile.Identity(saved);
            bool Current()
            {
                if (closing || exitPending || automaticStartupCancelledByUser || !StartupRegistration.Enabled) return false;
                var now = vault.Load();
                var currentSettings = startupPreferencesStore!.Load();
                if (currentSettings.Mode != preferences.Mode || currentSettings.ProfileSlot != preferences.ProfileSlot) return false;
                if (preferences.Mode == StartupConnectionMode.Always && preferences.ProfileSlot == null && now.SelectedSlot != slot) return false;
                now = StartupPreferences.AtSlot(now, slot);
                return AutomaticStartupProfile.Problem(now).Length == 0 && AutomaticStartupProfile.Identity(now) == identity;
            }
            // Explorer may still be initializing at logon. Do not start an
            // uncontrollable connection without a tray presence.
            for (int attempt = 0; tray == null && attempt < 15; attempt++)
            {
                cancellation.Token.ThrowIfCancellationRequested(); EnsureTray();
                if (tray == null) await Task.Delay(1000, cancellation.Token);
            }
            if (tray == null) { StartupNotice(new(false, "tray_unavailable", "Не удалось подготовить значок приложения. Откройте TARVIS и подключитесь вручную."), slot); return; }
            // Wait for a local network without generating probe traffic or repeating a start.
            waitingForNetwork = !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
            while (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            { cancellation.Token.ThrowIfCancellationRequested(); if (!Current()) return; await Task.Delay(1000, cancellation.Token); }
            waitingForNetwork = false;
            if (!Current()) return;
            if (profiles.SelectedSlot != slot)
            {
                if (dirty) return;
                Commit(StartupPreferences.AtSlot(vault.Load(), slot));
            }
            var runner = new AutomaticStartupConnection(
                async token => { var reply = await client.CallAsync(new(), token); token.ThrowIfCancellationRequested(); if (!closing) Update(reply); return reply; },
                token => managed.PrepareStartAsync(slot, token),
                async (start, expected, token) =>
                {
                    try
                    {
                        var reply = await connectionCommands.SendAsync(new() { Operation = "connect_if_idle", Start = start, ExpectedRuntime = expected }, token);
                        token.ThrowIfCancellationRequested();
                        if (!closing) Update(reply, connectionReply: true); return reply;
                    }
                    finally
                    {
                        if (ReferenceEquals(connectionCancellation, cancellation)) { connectionRequestInFlight = false; connectionCancellation = null; }
                        if (!closing) RefreshUiState();
                    }
                }, Current);
            var result = await runner.RunAsync(slot, cancellation.Token, saved.Profiles[slot].Mode);
            if (!result.Connected && Current()) StartupNotice(result, slot);
        }
        catch (OperationCanceledException)
        {
            if (!closing && !automaticStartupCancelledByUser)
                StartupNotice(waitingForNetwork
                    ? new(false, "network_unavailable", "Сеть не появилась вовремя. Откройте TARVIS и подключитесь после восстановления сети.")
                    : AutomaticStartupConnection.Failed(cancellation.IsCancellationRequested ? "start_not_confirmed" : "profile_changed"), slot);
        }
        catch (ProfileEditException error)
        {
            if (!closing && !automaticStartupCancelledByUser)
                StartupNotice(new(false, error.Code, ManagedProfiles.Redaction(profiles.Profiles[slot]).Clean(error.Message)), slot);
        }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Выполнить автоподключение", "Подключение", slot, "error"));
            if (!closing && !automaticStartupCancelledByUser)
                StartupNotice(new(false, "startup_failed", "Не удалось запустить выбранный профиль. Откройте TARVIS и проверьте параметры и службу подключения."), slot);
        }
        finally
        {
            automaticStartupCancellation = null;
            if (ReferenceEquals(connectionCancellation, cancellation)) { connectionCancellation = null; connectionRequestInFlight = false; }
            if (!closing && !automaticStartupCancelledByUser && !dirty && profiles.SelectedSlot == slot)
            {
                string message = notice.Text; var severity = notification?.Severity;
                try
                {
                    var latest = vault.Load();
                    if (latest.SelectedSlot == slot) { profiles = latest; RefreshProfiles(); }
                }
                catch { }
                notice.Text = message;
                if (notification != null && severity != null) notification.Severity = severity.Value;
            }
            if (!closing) { RefreshUiState(); TryDeliverStartupNotification(); }
        }
    }
    private void StartupNotice(AutomaticStartupResult result, int slot)
    {
        if (closing || automaticStartupCancelledByUser) return;
        notice.Text = result.Message;
        if (notification != null)
        {
            notification.Severity = result.Informational ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
            if (!result.Informational)
                SetCorrection(new(result.Code == "profile_incomplete" ? "Настроить профиль" : "Открыть подключение",
                    result.Code == "profile_incomplete" ? "Параметры профиля" : "Подключение"), slot);
        }
        pendingStartupNotification = result; TryDeliverStartupNotification();
    }
    private void TryDeliverStartupNotification()
    {
        if (pendingStartupNotification is { } result && tray?.NotifyStartup(result.Message, result.Informational) == true)
            pendingStartupNotification = null;
    }
}

using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private bool exitPending;
    private async Task ExitForInstallerAsync()
    {
        if (closing || exitPending) return;
        try
        {
            if (dirty) SaveProfile();
        }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Сохранить профиль перед обслуживанием", "Параметры профиля", profiles.SelectedSlot, "error"));
            notice.Text = "Перед обслуживанием TARVIS сохраните или отмените несохранённые изменения профиля.";
            tray?.NotifyConnectionProblem(notice.Text);
            return;
        }
        await ExitAsync();
    }

    private async Task ExitAsync(bool preserveStartupResume = false)
    {
        if (closing || exitPending) return;
        exitPending = true;
        try
        {
            if (serverMutations.Completion is { } completion)
            {
                notice.Text = "Завершаем операцию на сервере перед выходом…";
                SetBusyVisual(true); RefreshTray();
                await completion;
            }
            if (!preserveStartupResume) ClearStartupResume();
            CancelAutomaticStartup();
            speedTestCancellation?.Cancel();
            connectionCancellation?.Cancel();
            trustedResumeCancellation?.Cancel();
            managedCancellation?.Cancel();
            serverCancellation?.Cancel();
            updateCancellation?.Cancel();
            activeDialog?.Hide();
            notice.Text = "Отключаем соединение перед выходом…";
            SetBusyVisual(true); RefreshTray();
            await connectionCommands.StopForExitAsync(PipeClient.IsServiceStopped, PipeClient.IsConfiguredForAnotherUser);
            // Finish an already requested toggle-off before the polling loop
            // disappears. A best-effort hotspot action must not trap the app
            // after the VPN was successfully stopped.
            if (mobileHotspot.StopRequested)
            {
                try
                {
                    var reply = await client.CallAsync(new());
                    if (reply.Ok && reply.Snapshot?.State is "disconnected" or "error" or "vpn_conflict")
                        await mobileHotspot.StopOwnedAsync();
                }
                catch (Exception error) when (error is MobileHotspotException or IOException or OperationCanceledException or UnauthorizedAccessException)
                { tray?.NotifyConnectionProblem("VPN остановлен. Состояние хот-спота проверьте в параметрах Windows."); }
            }
            vkTurnCancellation?.Cancel();
            if (vkTurnWork != null) await vkTurnWork;
            await vkAccounts.DisposeAsync();
            foreach (var browser in vkBrowserEnvironments.Values) await browser.Network.DisposeAsync();
            vkBrowserEnvironments.Clear();
            closing = true;
            Close();
        }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Выход из приложения", "Подключение", snapshot?.Slot, "error"));
            connectionCommands.CancelExit();
            notice.Text = "Не удалось подтвердить отключение. Приложение осталось в трее. Проверьте подключение и повторите выход.";
            if (notification != null) notification.Severity = InfoBarSeverity.Error;
            tray?.NotifyConnectionProblem(notice.Text);
        }
        finally
        {
            exitPending = false;
            if (!closing) { SetBusyVisual(busy); RefreshUiState(); }
        }
    }
}

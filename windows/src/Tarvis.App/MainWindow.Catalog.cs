using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly List<(string Placement, StackPanel Panel)> optionalPanels = [];
    private readonly List<Button> optionalButtons = [];
    private IReadOnlyList<RemoteOptionalAction>? optionalActions;
    private bool catalogLoading, catalogFailed;
    private readonly RemoteCatalogRefreshSchedule catalogSchedule = new();
    private readonly DispatcherTimer catalogTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly CancellationTokenSource catalogLifetime = new();
    private void InitializeCatalogRefresh()
    {
        catalogTimer.Tick += async (_, _) =>
        {
            if (!closing && !busy && activeDialog == null && (AppWindow.IsVisible || tray != null)) await LoadOptionalActionsAsync();
        };
        catalogTimer.Start();
        Closed += (_, _) => { catalogTimer.Stop(); catalogLifetime.Cancel(); };
    }
    private StackPanel OptionalActions(string placement)
    {
        var panel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        optionalPanels.Add((placement, panel)); RenderOptionalActions(); return panel;
    }
    private async Task LoadOptionalActionsAsync(bool force = false)
    {
        if (catalogLoading || closing || !catalogSchedule.TryBegin(DateTimeOffset.UtcNow, force)) return;
        catalogLoading = true; catalogFailed = false;
        try { optionalActions = await remoteGateway.CatalogAsync(catalogLifetime.Token); if (!closing) RenderOptionalActions(); }
        catch { optionalActions ??= []; catalogFailed = true; } // Retain the last presentation during a temporary outage.
        finally { catalogLoading = false; catalogSchedule.Complete(DateTimeOffset.UtcNow, !catalogFailed); }
    }
    private async Task RefreshOptionalActionsAsync()
    {
        if (catalogLoading) { notice.Text = "Возможности сервиса уже загружаются. Дождитесь завершения запроса."; return; }
        await LoadOptionalActionsAsync(force: true);
        if (catalogFailed)
        {
            if (notification != null) notification.Severity = InfoBarSeverity.Warning;
            notice.Text = "Не удалось обновить возможности сервиса. Повторите позже; обычные подключения доступны.";
        }
        else ShowSuccess(optionalActions is { Count: > 0 } ? "Возможности сервиса обновлены." : "Проверка завершена. Сервис сейчас не предлагает дополнительных действий.");
    }
    private void RenderOptionalActions()
    {
        // Refreshed cards must release their former buttons and click handlers.
        foreach (var old in optionalButtons) actionButtons.Remove(old);
        optionalButtons.Clear();
        optionalAttentionTargets.Clear();
        var connectionAction = optionalActions?.FirstOrDefault(a => a.Placement == "tunnel" && a.ButtonVisible);
        optionalConnectionFooterAction.Visibility = connectionAction == null ? Visibility.Collapsed : Visibility.Visible;
        optionalConnectionFooterLabel.Text = connectionAction?.Label ?? "";
        if (connectionAction != null) Help(optionalConnectionFooterAction, connectionAction.Message + " Откроется окно выбора: продолжить на странице сервиса или добавить уже полученную ссылку.");
        var footer = optionalActions?.FirstOrDefault(a => a.Placement == "about" && a.ButtonVisible);
        optionalFooterAction.Visibility = footer == null ? Visibility.Collapsed : Visibility.Visible;
        optionalFooterLabel.Text = footer?.Label ?? "";
        optionalFooterGroup.Visibility = connectionAction != null || footer != null ? Visibility.Visible : Visibility.Collapsed;
        if (footer != null) Help(optionalFooterAction, footer.Form?.Message ?? footer.Message);
        foreach (var (placement, panel) in optionalPanels)
        {
            panel.Children.Clear();
            var action = optionalActions?.FirstOrDefault(a => a.Placement == placement);
            panel.Visibility = action == null || (placement is "profile" or "tunnel") && profiles.Profiles[profiles.SelectedSlot].Managed ? Visibility.Collapsed : Visibility.Visible;
            if (action == null) continue;
            var details = new StackPanel { Spacing = 8 }; foreach (string block in PresentationText.Blocks(action.Message)) details.Children.Add(Paragraph(block));
            if (action.ButtonVisible)
            {
                var open = Button(action.Label, () => OpenOptionalActionAsync(placement), operation: "Открыть действие сервиса");
                optionalButtons.Add(open);
                Help(open, action.Form?.Message ?? action.Message); details.Children.Add(open);
            }
            else
            {
                var more = Button("Подробнее", () => OpenOptionalDetailsAsync(action), "Открыть дополнительную информацию и показать соответствующий блок.");
                optionalButtons.Add(more); details.Children.Add(more);
            }
            panel.Children.Add(OptionalCard(panel, action.Title, details));
        }
        RefreshTray();
    }

    private async Task OpenOptionalActionAsync(string placement)
    {
        // Каталог содержит короткоживущие непрозрачные разрешения. Нельзя
        // использовать их до конца жизни окна из единственного стартового GET.
        try { optionalActions = await remoteGateway.CatalogAsync(); }
        catch { throw new Tarvis.Core.ProfileEditException("Не удалось обновить доступные действия. Проверьте интернет и повторите попытку."); }
        RenderOptionalActions();
        var action = optionalActions.FirstOrDefault(a => a.Placement == placement);
        if (action == null || !action.ButtonVisible) throw new Tarvis.Core.ProfileEditException("Сервис больше не предлагает это действие. Доступные варианты обновлены.");
        if (action.Form is { } form) await OpenActionFormAsync(action, form);
        else
        {
            if (placement == "tunnel")
            {
                var result = await ConnectionActionDialog(action).ShowAsync();
                if (result == ContentDialogResult.Secondary) { NavigateTo("Импорт и экспорт"); return; }
                if (result != ContentDialogResult.Primary) return;
            }
            if (!await OpenManagedLaunchAsync(new() { Url = action.Url, Fallback = action.Fallback }))
                throw new Tarvis.Core.ProfileEditException("Не удалось открыть браузер. Проверьте приложение для HTTPS-ссылок в Windows.");
            notice.Text = "Ссылка передана браузеру или внешнему приложению. Продолжите действие там.";
        }
    }

    private ContentDialog ConnectionActionDialog(RemoteOptionalAction action)
    {
        var content = new StackPanel { Spacing = 12 };
        foreach (string block in PresentationText.Blocks(action.Message)) content.Children.Add(Paragraph(block));
        content.Children.Add(Paragraph("Если вы уже получили ссылку подключения, выберите «У меня есть ссылка», чтобы добавить её в приложение."));
        var dialog = Dialog(action.Title, content, action.Label, preferredWidth: 760);
        dialog.SecondaryButtonText = "У меня есть ссылка";
        return dialog;
    }
}

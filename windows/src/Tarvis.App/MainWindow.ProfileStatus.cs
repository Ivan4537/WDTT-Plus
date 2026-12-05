using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ProfileStatusSchedule statusSchedule = new();
    private readonly Dictionary<string, RemoteAccessStatus> managedStatuses = [];
    private readonly Dictionary<string, long> managedStatusCheckedAt = [];
    private readonly Dictionary<string, string> managedStatusErrors = [], dismissedManagedStatuses = [];
    private readonly InfoBar managedProfileNotice = new() { IsClosable = true, Margin = new Thickness(20, 8, 20, 0) };
    private readonly DispatcherTimer profileStatusTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool automaticStatusEnabled;
    private Button? statusUpdateButton, statusDetailsButton;
    private readonly List<(Border Critical, Border Caution)> profileStatusTints = [];

    private Border ProfileStatusCard(string title, params UIElement[] children)
    {
        var card = Card(title, "", children);
        var content = card.Child; card.Child = null;
        // Use native theme resources, including Windows high-contrast colors.
        // The tint sits below the content, so text and controls stay opaque.
        Border Tint(string resource) => (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource " + resource + "}' Opacity='0.65' CornerRadius='9' Margin='-16' IsHitTestVisible='False' Visibility='Collapsed'/>");
        var critical = Tint("SystemFillColorCriticalBackgroundBrush");
        var caution = Tint("SystemFillColorCautionBackgroundBrush");
        var layers = new Grid(); layers.Children.Add(critical); layers.Children.Add(caution); layers.Children.Add(content); card.Child = layers;
        profileStatusTints.Add((critical, caution)); return card;
    }

    private static string StatusSignature(Profile p, RemoteAccessStatus? status, string error) =>
        $"{p.Revision}|{p.PendingRevision}|{p.LastAllowConnect}|{status?.Title}|{status?.Message}|{status?.Detail}|{status?.Severity}|{status?.ActionAvailable}|{status?.ActionLabel}|{error}";

    private void BuildProfileStatusNotice()
    {
        statusUpdateButton = Button("Обновить подключение", UpdateManagedAsync);
        statusDetailsButton = Button("Подробнее", () => { NavigateTo("Доступ и хеши"); return Task.CompletedTask; }, "Открыть состояние доступа и доступные действия выбранного профиля.");
        managedProfileNotice.CloseButtonClick += (_, _) =>
        {
            var p = profiles.Profiles[profiles.SelectedSlot];
            managedStatuses.TryGetValue(p.Binding, out var status);
            dismissedManagedStatuses[p.Binding] = StatusSignature(p, status, managedStatusErrors.GetValueOrDefault(p.Binding, ""));
        };
    }

    private void RememberManagedStatus(int slot, RemoteAccessStatus status)
    {
        var p = profiles.Profiles[slot];
        if (!p.Managed) return;
        managedStatuses[p.Binding] = status; managedStatusCheckedAt[p.Binding] = p.AccessCheckedAt;
        managedStatusErrors.Remove(p.Binding); statusSchedule.Observed(p);
        if (profiles.SelectedSlot == slot) RefreshManagedStatusContent(p, status);
    }

    private void RefreshProfileStatusNotice()
    {
        var p = profiles.Profiles[profiles.SelectedSlot];
        managedStatuses.TryGetValue(p.Binding, out var status);
        string severity = status == null ? (p.LastAllowConnect == false ? "error" : "normal") : ManagedAccessPresentation.Create(p, status).Severity;
        bool critical = p.Managed && severity == "error";
        bool caution = p.Managed && !critical && (severity == "warning" || p.PendingRevision > p.Revision || managedStatusErrors.ContainsKey(p.Binding));
        foreach (var tint in profileStatusTints)
        {
            tint.Critical.Visibility = critical ? Visibility.Visible : Visibility.Collapsed;
            tint.Caution.Visibility = caution ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!p.Managed) { managedProfileNotice.IsOpen = false; return; }
        string error = managedStatusErrors.GetValueOrDefault(p.Binding, "");
        var update = ManagedUpdatePresentation.Create(p, status);
        bool hasText = !string.IsNullOrWhiteSpace(status?.Title + status?.Message + status?.Detail);
        string signature = StatusSignature(p, status, error);
        // This page already shows the full status in its tinted card. Avoid a
        // second copy of the same warning consuming the work area's height.
        managedProfileNotice.IsOpen = currentSection != "Доступ и хеши" &&
            !(currentSection == "Подключение" && update.Required && error.Length == 0) &&
            (update.Required || p.LastAllowConnect == false || hasText || error.Length > 0) && dismissedManagedStatuses.GetValueOrDefault(p.Binding) != signature;
        var clean = ManagedProfiles.Redaction(p);
        managedProfileNotice.Severity = critical ? InfoBarSeverity.Error : caution || error.Length > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        managedProfileNotice.Title = update.Required ? update.Title : status != null ? ManagedAccessPresentation.Create(p, status).Title : "Проверьте доступ к профилю";
        managedProfileNotice.Message = clean.Clean(string.Join(" ", new[] {
            status?.Message ?? "", status?.Detail ?? "",
            update.Required ? update.Message : "",
            status == null && p.LastAllowConnect == false ? "Подключение пока недоступно. Проверьте доступ, чтобы получить актуальные сведения." : "", error
        }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()));
        managedProfileNotice.ActionButton = update.Available ? statusUpdateButton : statusDetailsButton;
    }

    private void RequestProfileStatus()
    {
        if (automaticStatusEnabled) DispatcherQueue.TryEnqueue(() => _ = RefreshProfileStatusAutomaticallyAsync(interaction: true));
    }

    private async Task RefreshProfileStatusAutomaticallyAsync(bool interaction)
    {
        if (!automaticStatusEnabled || closing || busy || dirty || activeDialog != null || !vaultAvailable || !AppWindow.IsVisible) return;
        int slot = profiles.SelectedSlot; var profile = profiles.Profiles[slot];
        if (!statusSchedule.TryBegin(profile, interaction)) return;
        // Serialize with edits and explicit actions. A status response writes
        // access metadata; the form must adopt that revision before saving.
        busy = true; slots.IsEnabled = false; SetBusyVisual(true); RefreshUiState();
        foreach (var button in actionButtons) button.IsEnabled = false;
        try
        {
            var status = await ManagedCallAsync(async token =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(8));
                return await managed.CheckAsync(slot, token: timeout.Token);
            });
            RememberManagedStatus(slot, status);
        }
        catch (ProfileConflictException)
        { managedStatusErrors[profile.Binding] = "Сохранённые профили изменились. Обновите локальные данные перед следующей проверкой."; }
        catch (RemoteRequestException error)
        {
            if (error.Authoritative) managedStatuses.Remove(profile.Binding);
            managedStatusErrors[profile.Binding] = "Не удалось обновить статус. Показаны последние полученные сведения; проверка повторится позже.";
            recoveryLaunch = error.Presentation?.Action; recoverySlot = slot; recoveryBinding = profile.Binding;
        }
        catch (OperationCanceledException)
        { managedStatusErrors[profile.Binding] = "Обновление статуса прервано или сервис не ответил вовремя. Проверка повторится позже."; }
        catch
        { managedStatusErrors[profile.Binding] = "Статус сейчас недоступен. Проверка повторится позже; можно проверить доступ вручную."; }
        finally
        {
            busy = false; slots.IsEnabled = true;
            foreach (var button in actionButtons) button.IsEnabled = true;
            LoadManagedView(profiles.Profiles[profiles.SelectedSlot]);
            SetBusyVisual(false); RefreshUiState();
        }
    }
}

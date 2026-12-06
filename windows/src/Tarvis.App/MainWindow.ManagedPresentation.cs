using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly List<(TextBlock Summary, Button Primary, FrameworkElement More)> managedHashPanels = [];
    private FrameworkElement? managedNextStep;
    private readonly TextBlock managedNextText = Paragraph("");
    private Button? managedNextButton;
    private Func<Task>? managedNextAction;
    private ManagedUpdatePresentation ManagedUpdate(Profile profile) =>
        ManagedUpdatePresentation.Create(profile, managedStatuses.GetValueOrDefault(profile.Binding));
    private bool NeedsManagedSetup(Profile profile) => profile.Managed && ((!profile.VkTeams && HasPendingManagedAction()) ||
        (!profile.VkTeams && string.IsNullOrWhiteSpace(profile.Connection.Hashes)) || ManagedUpdate(profile).Required || profile.LastAllowConnect == false);
    private string ManagedSetupLabel() => !profiles.Profiles[profiles.SelectedSlot].VkTeams && HasPendingManagedAction() ? "Проверить готовность" :
        profiles.Profiles[profiles.SelectedSlot].LastAllowConnect == false ? "Посмотреть доступ" :
        ManagedUpdate(profiles.Profiles[profiles.SelectedSlot]) is { Required: true } update ? update.Available ? "Обновить подключение" : "Проверить доступ" :
        (!profiles.Profiles[profiles.SelectedSlot].VkTeams && string.IsNullOrWhiteSpace(profiles.Profiles[profiles.SelectedSlot].Connection.Hashes)) ? "Настроить ВК-хеши" : "Подключить";

    private FrameworkElement ManagedNextStep()
    {
        managedNextButton = Primary("Настроить ВК-хеши", () => managedNextAction?.Invoke() ?? Task.CompletedTask);
        return managedNextStep = ProfileStatusCard("Следующий шаг", managedNextText, managedNextButton);
    }

    private void RefreshManagedNextStep()
    {
        var profile = profiles.Profiles[profiles.SelectedSlot];
        bool needed = profile.Managed;
        string label = "", explanation = "", help = "";
        if (!profile.VkTeams && HasPendingManagedAction())
        {
            label = "Проверить готовность";
            explanation = "Получение ВК-хешей уже начато. Завершите его в окне ВК или браузере, затем нажмите «Проверить готовность».";
            help = "Получить результат уже начатого действия для этого профиля. Повторный вход и новые звонки не запускаются.";
            managedNextAction = CompleteManagedAsync;
        }
        else if (profile.LastAllowConnect == false)
        {
            label = "Посмотреть доступ";
            explanation = "Подключение пока недоступно. В разделе «Доступ и хеши» показаны причина, срок и доступные действия.";
            help = "Перейти к причине отказа и действиям, предложенным сервисом. Ничего не выполняется автоматически.";
            managedNextAction = () => { NavigateTo("Доступ и хеши"); return Task.CompletedTask; };
        }
        else if (ManagedUpdate(profile) is { Required: true } update)
        {
            label = update.Available ? "Обновить подключение" : "Проверить доступ";
            explanation = update.Message;
            help = update.Available ? "Загрузить и применить обновление выбранного профиля, подготовленное сервисом." :
                "Открыть состояние доступа и проверить, предлагает ли сервис обновление или другой необходимый шаг.";
            managedNextAction = update.Available ? UpdateManagedAsync : async () =>
            { NavigateTo("Доступ и хеши"); await RefreshManagedAsync(); };
        }
        else if ((!profile.VkTeams && string.IsNullOrWhiteSpace(profile.Connection.Hashes)))
        {
            label = "Настроить ВК-хеши";
            explanation = "Профиль добавлен. Для подключения нужны ВК-хеши: выберите доступный способ получения или вставьте свои ссылки.";
            help = "Открыть выбор способа заполнения ВК-хешей. Ничего не запускается до вашего выбора.";
            managedNextAction = () => ChooseManagedHashesAsync();
        }
        else needed = false;
        if (managedNextStep != null) managedNextStep.Visibility = needed ? Visibility.Visible : Visibility.Collapsed;
        managedNextText.Text = explanation;
        if (managedNextButton != null) { managedNextButton.Content = label; managedNextButton.IsEnabled = !busy; Help(managedNextButton, help); }
    }
    private async Task<bool> EnsureSavedForManagedAsync()
    {
        if (!dirty) return true;
        if (!await ConfirmAsync("Сохранить изменения?", "Перед продолжением нужно сохранить изменения выбранного профиля. При отмене они останутся в форме.", "Сохранить и продолжить")) return false;
        SaveProfile(); return true;
    }
    private bool HasPendingManagedAction() => pendingManagedLaunch is { CompletionKey.Length: > 0 } launch &&
        pendingManagedSlot == profiles.SelectedSlot && pendingManagedBinding == profiles.Profiles[profiles.SelectedSlot].Binding &&
        launch.CompletionExpires > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private FrameworkElement ManagedHashControls(bool compact)
    {
        var summary = Paragraph(""); summary.Opacity = .75;
        var primary = Primary("Настроить ВК-хеши", () => !profiles.Profiles[profiles.SelectedSlot].VkTeams && HasPendingManagedAction() ? CompleteManagedAsync() : ChooseManagedHashesAsync());
        var more = More("Другие действия", ("Выбрать другой способ", () => ChooseManagedHashesAsync()));
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(summary); panel.Children.Add(ActionButtons(primary, more));
        if (compact)
        {
            var link = new HyperlinkButton { Content = "Доступ и действия сервиса", Padding = new Thickness(0) };
            Help(link, "Перейти к проверке доступа, обновлениям и восстановлению этого управляемого профиля.");
            link.Click += (_, _) => { if (!busy) NavigateTo("Доступ и хеши"); }; panel.Children.Add(link);
        }
        managedHashPanels.Add((summary, primary, more)); return panel;
    }

    private void RefreshManagedActionControls()
    {
        var profile = profiles.Profiles[profiles.SelectedSlot];
        bool pending = !profile.VkTeams && HasPendingManagedAction();
        if (serviceActionButton != null)
        {
            managedStatuses.TryGetValue(profile.Binding, out var status);
            bool available = profile.Managed && status?.ActionAvailable == true && !string.IsNullOrWhiteSpace(status.ActionLabel);
            serviceActionButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            serviceActionButton.IsEnabled = !busy && available;
            if (available) { serviceActionButton.Content = ManagedProfiles.Redaction(profile).Clean(status!.ActionLabel); Help(serviceActionButton, ManagedProfiles.Redaction(profile).Clean(status.Message) + " Открывается отдельно от получения ВК-хешей, только после подтверждения."); }
        }
        int count = profile.Connection.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
        foreach (var item in managedHashPanels)
        {
            item.Primary.Content = profile.VkTeams ? "Выбрать режим ВК" : pending ? "Проверить готовность" : count == 0 ? "Настроить ВК-хеши" : "Изменить ВК-хеши";
            item.Summary.Text = profile.VkTeams ? "Режим «Без аккаунта»: вход в ВК и ВК-хеши не нужны." : pending ? "Завершите начатое получение в окне ВК или браузере, затем нажмите «Проверить готовность»." :
                count == 0 ? "Для подключения нужны ВК-хеши. Получите их через ВК или вставьте свои ссылки." : $"Сохранено хешей: {count} из 4. Новый набор заменит прежний после сохранения.";
            if (!profile.VkTeams && !pending && count == 0 && snapshot is { State: "vpn_ready" or "proxy_ready" } running && running.Slot == profiles.SelectedSlot)
                item.Summary.Text += " Работающее подключение использует параметры на момент запуска. Для следующего подключения заполните хеши в сохранённом профиле.";
            item.More.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
            item.Primary.IsEnabled = !busy && profile.Managed;
            Help(item.Primary, profile.VkTeams ? "Выбрать режим ВК: «Без аккаунта», «С аккаунтом» или «Анонимно». Вход и хеши для гостевого подключения не нужны." :
                pending ? "Проверить результат уже начатого получения и сохранить его только в этот VPN-профиль. Новые звонки и повторный вход не запускаются." :
                "Открыть выбор способа: получить через ВК, вставить свои ссылки или восстановить значения, если сервис это предлагает. До выбора ничего не запускается.");
        }
        if (serviceUpdateRow != null) serviceUpdateRow.Visibility = ManagedUpdate(profile).Available ? Visibility.Visible : Visibility.Collapsed;
        if (serviceRecoveryRow != null) serviceRecoveryRow.Visibility = HasManagedRecovery() ? Visibility.Visible : Visibility.Collapsed;
        if (serviceSubmitRow != null) serviceSubmitRow.Visibility = !profile.VkTeams && profile.Exchange.SubmitAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (serviceExtras != null) serviceExtras.Visibility = HasManagedRecovery() || profile.CachedAction.Available || !profile.VkTeams && profile.Exchange.SubmitAvailable ? Visibility.Visible : Visibility.Collapsed;
    }
}

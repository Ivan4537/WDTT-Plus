using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task<int?> SelectManagedDestinationAsync(ProfileStore store, RemoteDelivery delivery)
    {
        var candidates = store.Profiles.Where(p => !p.Managed).ToArray();
        if (candidates.Length == 0) throw new ProfileEditException("Все три места заняты профилями сервиса. Чтобы добавить новый, удалите ненужный профиль с этого компьютера в разделе «Доступ и хеши».");
        int suggested = Array.FindIndex(candidates, p => !ConnectionPresentation.HasConnection(p) && p.Server == null);
        var target = new ComboBox { Header = "Куда добавить подключение", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = candidates.Select(p => p.DisplayName + (!ConnectionPresentation.HasConnection(p) && p.Server == null ? " · пустой" : " · уже настроен")).ToArray(), SelectedIndex = Math.Max(0, suggested) };
        var panel = new StackPanel { Spacing = 12 };
        string title = ConnectionLink.NormalizeName(delivery.Connection?.Name ?? "");
        panel.Children.Add(Paragraph(title.Length > 0 ? "Новое подключение: «" + title + "»." : "Получено новое подключение."));
        panel.Children.Add(target); panel.Children.Add(Paragraph("Выберите пустое место или обычный профиль для замены. Перед заменой программа попросит подтверждение."));
        if (await Dialog("Добавить подключение", panel, "Сохранить").ShowAsync() != ContentDialogResult.Primary) return null;
        var selected = candidates[target.SelectedIndex];
        if ((ConnectionPresentation.HasConnection(selected) || selected.Server != null) &&
            !await ConfirmAsync("Заменить «" + selected.DisplayName + "»?", "Сохранённые параметры подключения и локальный SSH-доступ этого профиля будут заменены. Другие профили сохранятся.", "Заменить")) return null;
        await RemoveVkProfileAsync(selected.Slot);
        return selected.Slot;
    }

    private async Task ChooseManagedHashesAsync(RemoteAccessStatus? status = null)
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot; var profile = profiles.Profiles[slot];
        if (!profile.Managed) throw new ProfileEditException("Выберите профиль, добавленный по ссылке сервиса.");
        status ??= managedStatuses.GetValueOrDefault(profile.Binding);
        var clean = ManagedProfiles.Redaction(profile);
        long expires = status is { ContinuationExpires: > 0 } ? status.ContinuationExpires : profile.ContinuationExpires;
        bool automatic = RemoteProfileRules.CanContinue(profile.ContinuationKey,
            profile.ContinuationUrl, status?.ContinuationAvailable, expires,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var panel = new StackPanel { Spacing = 12,
            ChildrenTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection { new Microsoft.UI.Xaml.Media.Animation.RepositionThemeTransition() } };
        panel.Children.Add(Paragraph("Для профиля «" + profile.DisplayName + "». Выберите режим подключения ВК."));
        var mode = new ComboBox { Header = "Звонки ВК", ItemsSource = VkModeNames,
            SelectedIndex = profile.VkTeams ? 0 : profile.VkAuthorized ? 1 : 2, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(mode);
        var explanation = Paragraph(""); panel.Children.Add(explanation);
        var actions = new StackPanel { Spacing = 8,
            ChildrenTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection { new Microsoft.UI.Xaml.Media.Animation.RepositionThemeTransition() } };
        panel.Children.Add(actions);
        int choice = 0;
        var dialog = Dialog("Режим ВК и подключение", panel, "Готово", preferredWidth: 560);
        dialog.DefaultButton = ContentDialogButton.Primary;
        Button Option(string label, string description, int value, bool enabled = true)
        {
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(Paragraph(description));
            var button = new Button { Content = content, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14) };
            Help(button, description); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => { choice = value; dialog.Hide(); };
            return button;
        }
        var accountAction = Option("Аккаунт и хеши ВК", "Вход и ВК-хеши сохраняются только в этом профиле. Существующие хеши можно оставить.", 5);
        var manualAction = Option("Вставить ВК-хеши", "Добавить 1–4 хеша или ссылки звонков.", 3);
        var serviceAction = Option("Получить ВК-хеши", automatic ? "Открыть получение ВК-хешей во встроенном окне." : "Получение через сервис сейчас недоступно.", 2, automatic);
        var browserAction = Option("Получить в браузере", automatic ? "Открыть страницу сервиса во внешнем браузере." : "Получение через сервис сейчас недоступно.", 4, automatic);
        var otherActions = Details("Другие способы", manualAction, browserAction);
        var savedHashes = Paragraph("");
        var savedAction = Option(clean.Clean(profile.Exchange.Label), clean.Clean(profile.Exchange.Message), 1);
        actions.Children.Add(accountAction); actions.Children.Add(savedHashes); actions.Children.Add(savedAction);
        actions.Children.Add(serviceAction); actions.Children.Add(otherActions);
        void UpdateMode()
        {
            explanation.Text = VkModeDescription(mode.SelectedIndex) + (mode.SelectedIndex switch {
                0 => " Нажмите «Готово», затем «Подключить».",
                1 => " Откройте «Аккаунт и хеши ВК», чтобы завершить настройку.",
                _ => " Сохранён для совместимости; использует ВК-хеши без входа."
            });
            accountAction.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            int count = profile.Connection.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
            savedHashes.Text = count > 0 ? $"В профиле сохранено ВК-хешей: {count} из 4. Их можно оставить." : "В этом профиле пока нет ВК-хешей. Выберите способ получения или вставьте готовые.";
            savedHashes.Visibility = mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            serviceAction.Visibility = mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            otherActions.Visibility = mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            savedAction.Visibility = mode.SelectedIndex == 2 && profile.Exchange.ActionAvailable ? Visibility.Visible : Visibility.Collapsed;
        }
        mode.SelectionChanged += (_, _) => UpdateMode(); UpdateMode();
        var result = await dialog.ShowAsync();
        if (choice == 0 && result != ContentDialogResult.Primary) return;
        if (closing || !AppWindow.IsVisible || profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != profile.Binding) return;
        if (choice is 1 or 3 && HasPendingManagedAction() && !await ConfirmAsync("Заменить текущий способ?", "Сейчас ожидается результат получения ВК-хешей. Сохранение другим способом заменит набор в этом профиле. Если вы уже завершили вход, сначала проверьте готовность на главном экране.", "Выбрать другой способ")) return;
        if (!await SetVkModeAsync(mode.SelectedIndex)) { LoadProfile(); return; }
        LoadProfile();
        switch (choice)
        {
            case 5: await OpenVkAccountAsync(); break;
            case 1: await InvokeExchangeAsync(); NavigateTo("Подключение"); break;
            case 2: await ContinueManagedCoreAsync(false, fromChoice: true); break;
            case 3: await EnterManagedHashesAsync(slot); break;
            case 4: await ContinueManagedCoreAsync(true, fromChoice: true); break;
            default: NavigateTo("Подключение"); notice.Text = profiles.Profiles[slot].VkTeams ? "Профиль готов. Нажмите «Подключить» — вход в ВК и хеши не нужны." : "Режим ВК сохранён."; break;
        }
    }

    private async Task EnterManagedHashesAsync(int slot)
    {
        var field = new SecretBox { Header = "ВК-хеши или ссылки звонков", MaxLength = 4096 };
        Help(field, "Полный набор от одного до четырёх хешей или ссылок ВК Звонков. Он заменит прежний набор только этого профиля.");
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Paragraph("Вставьте от одного до четырёх хешей или ссылок ВК Звонков — через запятую, пробел или с новой строки. Они заменят прежний набор в этом профиле.")); panel.Children.Add(field);
        var dialog = Dialog("Заполнить ВК-хеши вручную", panel, "Сохранить");
        ValidateForm(dialog, () => { string? value = VkHashes.Normalize(field.Password); if (string.IsNullOrEmpty(value) || value.Split(',').Length > 4) throw new ProfileEditException("Введите от одного до четырёх корректных ВК-хешей или ссылок звонков."); });
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await ManagedCallAsync(async token => { await managed.SetLocalHashesAsync(slot, field.Password, token); return true; });
            ClearPendingHashAcquisition(slot);
        }
        finally { field.Password = ""; }
        ReloadAfterManaged(); NavigateTo("Подключение"); notice.Text = "ВК-хеши сохранены. Нажмите «Подключить», когда будете готовы.";
    }
}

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
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Paragraph("Для профиля «" + profile.DisplayName + "». Выберите, как добавить ВК-хеши для подключения."));
        panel.Children.Add(Paragraph(profile.VkAuthorized ? "Режим «С аккаунтом». Вход и новые хеши настраиваются в меню аккаунта этого профиля."
            : "ВК ограничил анонимное подключение. Рекомендуем «С аккаунтом»."));
        if (!string.IsNullOrEmpty(profile.Connection.Hashes)) panel.Children.Add(Paragraph("В профиле уже есть хеши. После сохранения новый набор заменит прежний."));
        int choice = 0;
        var dialog = Dialog("Как добавить ВК-хеши", panel, preferredWidth: 560); dialog.CloseButtonText = "Позже";
        Button Option(string label, string description, int value, bool enabled = true, string? help = null, bool add = true)
        {
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(Paragraph(description));
            var button = new Button { Content = content, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14) };
            Help(button, string.IsNullOrWhiteSpace(help) ? description : help); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => { choice = value; dialog.Hide(); };
            if (add) panel.Children.Add(button);
            return button;
        }

        Option(profile.VkAuthorized ? "Аккаунт и хеши ВК" : "С аккаунтом ВК · рекомендуем", "Войдите в аккаунт этого профиля. Если хешей ещё нет, нажмите «Получить ВК-хеши», затем «Применить». Существующие хеши можно оставить.", 5);
        Option("Заполнить вручную", "Вставить 1–4 хеша или ссылки ВК Звонков.", 3,
            help: "Если у вас уже есть хеши или ссылки ВК Звонков, вставьте их сюда. Можно добавить от одного до четырёх значений, разделив их пробелом, запятой или новой строкой.");
        var external = new Button { Content = "Получить хеши на странице сервиса", IsEnabled = automatic };
        Help(external, "Открывается отдельный способ получения ВК-хешей. Вход для звонков «С аккаунтом» настраивается в меню «Аккаунт ВК».");
        external.Click += (_, _) => { choice = 4; dialog.Hide(); };
        if (!profile.VkAuthorized) panel.Children.Add(Details("Другие способы получения",
            Paragraph("Эти способы добавляют ВК-хеши, но не подключают аккаунт для звонков. Для работы «С аккаунтом» выберите рекомендуемый способ выше."),
            Option("Получить автоматически", automatic ? "Отдельное получение ВК-хешей во встроенном окне." : "Сейчас недоступно.", 2, automatic, add: false), external));
        if (profile.Exchange.ActionAvailable)
            panel.Children.Add(Details("Сохранённые хеши", Option(clean.Clean(profile.Exchange.Label), clean.Clean(profile.Exchange.Message), 1,
                help: clean.Clean(profile.Exchange.Help), add: false)));
        await dialog.ShowAsync();
        if (closing || !AppWindow.IsVisible || profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != profile.Binding) return;
        if (choice is 1 or 3 && HasPendingManagedAction() && !await ConfirmAsync("Заменить текущий способ?", "Сейчас ожидается результат получения ВК-хешей. Сохранение другим способом заменит набор в этом профиле. Если вы уже завершили вход, сначала проверьте готовность на главном экране.", "Выбрать другой способ")) return;
        switch (choice)
        {
            case 5:
                if (!profiles.Profiles[slot].VkAuthorized)
                {
                    if (ConnectionPresentation.CanStopRuntime(snapshot)) throw new ProfileEditException("Сначала отключите соединение, чтобы сменить режим ВК.");
                    if (!await ConfirmAsync("Использовать аккаунт ВК?", VkAccountPolicy.RiskNotice, "Использовать")) break;
                    var candidate = ProfileEdits.Clone(profiles); var selected = candidate.Profiles[slot]; selected.VkAuthorized = true;
                    selected.Options.VkCallsPreflight = false; if (selected.VkAccountId.Length == 0) selected.VkAccountId = Guid.NewGuid().ToString("D"); Commit(candidate);
                }
                await OpenVkAccountAsync(); break;
            case 1: await InvokeExchangeAsync(); NavigateTo("Подключение"); break;
            case 2: await ContinueManagedCoreAsync(false, fromChoice: true); break;
            case 3: await EnterManagedHashesAsync(slot); break;
            case 4: await ContinueManagedCoreAsync(true, fromChoice: true); break;
            default: notice.Text = "Продолжить настройку ВК-хешей можно в разделе «Доступ и хеши»."; break;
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

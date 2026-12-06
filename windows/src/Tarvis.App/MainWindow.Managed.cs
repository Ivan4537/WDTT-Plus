using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly StackPanel managedStatus = new() { Spacing = 10 };
    private CancellationTokenSource? managedCancellation;
    private RemoteLaunch? pendingManagedLaunch, recoveryLaunch;
    private int pendingManagedSlot = -1;
    private string pendingManagedBinding = "";
    private int recoverySlot = -1;
    private string recoveryBinding = "";
    private bool HasManagedRecovery() => recoveryLaunch != null && recoverySlot == profiles.SelectedSlot && recoveryBinding == profiles.Profiles[profiles.SelectedSlot].Binding;
    private readonly StackPanel remoteProfileActions = new() { Spacing = 10 };
    private Button? cachedActionButton, serviceActionButton;
    private FrameworkElement? profileActionControls, serviceUpdateRow, serviceRecoveryRow, serviceSubmitRow, serviceExtras;
    private FrameworkElement? managedHashesCard;
    private FrameworkElement ProfileActionControls()
    {
        profileActionControls = ManagedHashControls(compact: true); return profileActionControls;
    }
    private void AddManagedControls()
    {
        managedEmpty = Card("Выбран обычный профиль", "Для профиля, добавленного по ссылке сервиса, здесь появятся срок доступа и доступные действия.",
            Button("Перейти к импорту", () => { NavigateTo("Импорт и экспорт"); return Task.CompletedTask; }));
        body.Children.Add(managedEmpty);
        cachedActionButton = Button("Действие при потере связи", CachedManagedAsync);
        var panel = new StackPanel { Spacing = 12 };
        serviceActionButton = Primary("Действие профиля", OpenManagedServiceActionAsync);
        serviceUpdateRow = ActionRow("Обновление подключения", "Сохранить настройки, предложенные сервисом. Они начнут действовать после переподключения.", "Применить обновление", UpdateManagedAsync);
        panel.Children.Add(ProfileStatusCard("Доступ к профилю", managedStatus,
            ActionButtons(serviceActionButton, Button("Проверить доступ", RefreshManagedAsync)), serviceUpdateRow));
        panel.Children.Add(managedHashesCard = Card("Подключение через ВК", "Выберите подходящий режим подключения.", ManagedHashControls(compact: false)));
        serviceRecoveryRow = ActionRow("Восстановление доступа", "Открыть страницу, которую сервис предложил после ошибки доступа.", "Открыть действие восстановления", RecoveryManagedAsync);
        serviceSubmitRow = ActionRow("Передать сохранённые хеши", "Отправить сервису полный текущий набор после подтверждения. Локальное подключение этим действием не меняется.", "Передать полный набор хешей", SubmitExchangeAsync);
        serviceExtras = Details("Восстановление и дополнительные действия", remoteProfileActions, cachedActionButton, serviceRecoveryRow, serviceSubmitRow);
        panel.Children.Add(serviceExtras);
        panel.Children.Add(Details("Удаление профиля",
            ActionRow("Удалить локальный профиль", "Удалить это подключение с компьютера. Доступ на сервисе сохранится.", "Удалить локальный профиль", ForgetManagedAsync)));
        managedControls = panel; body.Children.Add(panel);
        LoadManagedActions(profiles.Profiles[profiles.SelectedSlot]);
    }
    private void LoadManagedView(Profile p)
    {
        // Connect/action calls can perform their own access check. Never pair
        // a newer saved decision with presentation from an older check.
        if (p.Managed && managedStatuses.TryGetValue(p.Binding, out var previous) &&
            (previous.AllowConnect != p.LastAllowConnect || managedStatusCheckedAt.GetValueOrDefault(p.Binding, -1) != p.AccessCheckedAt))
        { managedStatuses.Remove(p.Binding); managedStatusCheckedAt.Remove(p.Binding); }
        foreach (var field in new Control[] { name, host, password, hashes, dtls, wg, local }) field.IsEnabled = !p.Managed;
        RefreshManagedStatusContent(p, managedStatuses.GetValueOrDefault(p.Binding));
        LoadManagedActions(p);
    }
    private async Task<T> ManagedCallAsync<T>(Func<CancellationToken, Task<T>> call)
    {
        using var cancellation = new CancellationTokenSource(); managedCancellation = cancellation;
        try { return await call(cancellation.Token); }
        finally
        {
            managedCancellation = null;
            // Access checks and action starts also save the vault. The form
            // must adopt our own write before a later Save uses its revision.
            // Never discard an existing user draft after a failed operation.
            if (!dirty)
            {
                try { ReloadAfterManaged(); }
                catch { /* Preserve the original operation/error; saving still uses CAS. */ }
            }
        }
    }
    private void ReloadAfterManaged()
    { profiles = vault.Load(); RefreshProfiles(); }
    private async Task ReceiveManagedAsync(string link)
    {
        _ = RemoteDocuments.DocumentLink(link);
        if (!vaultAvailable) throw new ProfileEditException("Сначала восстановите хранилище профилей.");
        if (!await ConfirmAsync("Открыть ссылку профиля?", "Приложение получит настройки у сервиса. Для нового подключения вы выберете место сохранения. Обновление будет сохранено в соответствующий профиль." +
            (dirty ? " Ваши изменения текущего профиля будут сначала сохранены." : ""), dirty ? "Сохранить и получить" : "Получить")) return;
        if (dirty) SaveProfile();
        var result = await ManagedCallAsync(token => managed.ReceiveActivationAsync(link, SelectManagedDestinationAsync, token));
        if (result == null) { notice.Text = "Сохранение профиля отменено. Можно открыть ссылку повторно."; return; }
        int slot = result.Slot;
        ClearPendingDocument(); pendingManagedLaunch = recoveryLaunch = null;
        ReloadAfterManaged();
        if (result.Kind == "base" && result.WasEmpty)
        {
            var draft = ProfileEdits.Clone(profiles).Profiles[slot]; draft.Mode = "vpn";
            Commit(ProfileEdits.ReplaceManagedLocal(profiles, draft));
        }
        if (result.Status != null) RememberManagedStatus(slot, result.Status);
        if (result.Kind == "update") RememberReturnedDocument(link, profiles.Profiles[slot].Binding);
        notice.Text = result.Kind == "update" ? "Обновление сохранено в соответствующий профиль." : "Подключение сохранено. Выберите режим ВК.";
        NavigateTo("Доступ и хеши");
        if (result.Kind != "update") await ChooseManagedHashesAsync(result.Status);
    }
    private async Task RefreshManagedAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot;
        var result = await ManagedCallAsync(token => managed.CheckAsync(slot, force: true, token));
        ReloadAfterManaged(); RememberManagedStatus(slot, result);
        if (result.AllowConnect) ShowSuccess("Доступ проверен. Состояние профиля обновлено.");
        else { if (notification != null) notification.Severity = InfoBarSeverity.Warning; notice.Text = "Подключение пока недоступно. Причина и доступные действия показаны в карточке профиля."; }
    }
    private async Task UpdateManagedAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot;
        var status = await ManagedCallAsync(token => managed.CheckAsync(slot, token: token));
        RememberManagedStatus(slot, status);
        var update = ManagedUpdatePresentation.Create(profiles.Profiles[slot], status);
        if (!update.Available)
        {
            NavigateTo("Доступ и хеши");
            if (!update.Required) ShowSuccess(update.Message);
            else
            {
                if (notification != null) notification.Severity = InfoBarSeverity.Informational;
                notice.Text = update.Message;
            }
            return;
        }
        await ManagedCallAsync(token => managed.UpdateAsync(slot, token)); ReloadAfterManaged();
        ShowSuccess("Новые настройки сохранены. Переподключитесь, чтобы начать их использовать.");
    }
    private async Task OpenManagedServiceActionAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot; var profile = profiles.Profiles[slot];
        if (!profile.Managed || !managedStatuses.TryGetValue(profile.Binding, out var status) || !status.ActionAvailable || string.IsNullOrWhiteSpace(status.ActionLabel))
            throw new ProfileEditException("Сервис пока не предложил действие для этого профиля. Сначала проверьте доступ.", "managed_access");
        var clean = ManagedProfiles.Redaction(profile); string label = clean.Clean(status.ActionLabel);
        var view = ManagedAccessPresentation.Create(profile, status);
        if (await Dialog(label, ManagedActionContent(profile,
            string.Join("\n\n", new[] { view.Message, view.Detail }.Where(x => x.Length > 0)),
            "Продолжите на странице сервиса. Состояние доступа можно проверить после завершения действия."), label).ShowAsync() != ContentDialogResult.Primary) return;
        var launch = await ManagedCallAsync(token => managed.BeginAsync(slot, token, useContinuation: false));
        if (!await OpenManagedLaunchAsync(launch)) throw new ProfileEditException("Не удалось открыть выданную страницу. Проверьте браузер и повторите действие.", "managed_access");
        notice.Text = "Страница сервиса открыта. После завершения нажмите «Проверить доступ».";
    }
    private Task ContinueManagedAsync() => ContinueManagedCoreAsync(false);
    private async Task ContinueManagedCoreAsync(bool external, bool fromChoice = false)
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot;
        if (HasPendingManagedAction())
        {
            if (!await ConfirmAsync("Начать заново?", "В этом профиле ещё ожидается результат предыдущего получения. Новый запрос может отменить его. Если вы уже закончили вход или получение, сначала нажмите «Проверить готовность».", "Начать заново")) return;
        }
        else if (!fromChoice && !await ConfirmAsync("Открыть получение ВК-хешей?", "Откроется вход ВК для выбранного VPN-профиля. При необходимости подтвердите аккаунт и доступ на официальной странице.", "Открыть")) return;
        var launch = await ManagedCallAsync(token => managed.BeginAsync(slot, token, useContinuation: true));
        if (!external && (launch.EmbeddedUrl.Length == 0 || launch.Browser == null))
        {
            pendingManagedLaunch = null;
            throw new ProfileEditException("Сервис не предоставил встроенное окно входа. Проверьте доступ и повторите получение. Внешний браузер можно выбрать отдельно в разделе «Другие способы».", "managed_access");
        }
        pendingManagedLaunch = launch; pendingManagedSlot = slot; pendingManagedBinding = profiles.Profiles[slot].Binding;
        if (!external)
        {
            string binding = pendingManagedBinding;
            var outcome = await ShowRemoteBrowserAsync(launch, slot, binding);
            if (outcome != BrowserOutcome.SafeFallback) return;
            if (profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != binding) return;
            // Every alternative gets a fresh server-authorized operation, only
            // after the previous host proved that no mutation was possible.
            launch = await ManagedCallAsync(token => managed.BeginAsync(slot, token, useContinuation: true));
            pendingManagedLaunch = launch;
            if (launch.Browser?.Compatible == null)
            {
                pendingManagedLaunch = null;
                throw new ProfileEditException("Сервис пока не предлагает совместимое встроенное окно. Внешний браузер можно выбрать отдельно в разделе «Другие способы».", "managed_access");
            }
            outcome = await ShowRemoteBrowserAsync(launch, slot, binding, compatible: true);
            if (outcome != BrowserOutcome.SafeFallback) return;
            if (profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != binding) return;
            launch = await ManagedCallAsync(token => managed.BeginAsync(slot, token, useContinuation: true));
            pendingManagedLaunch = launch;
        }
        // Desktop browsers start at the exact primary action page. Forcing
        // the mobile sign-in fallback also redirects already signed-in users
        // through login; successful OS launch does not prove that login resumed.
        if (!await OpenManagedLaunchAsync(launch)) throw new ProfileEditException("Браузер не открылся. Результат запроса сохранён до закрытия приложения; новое действие автоматически не выполнялось.");
        notice.Text = "Завершите получение в браузере, затем нажмите «Проверить готовность» в ВК-хешах этого профиля. Новое получение автоматически не запускается.";
    }
    private static async Task<bool> OpenManagedLaunchAsync(RemoteLaunch launch)
    {
        foreach (string target in RemoteProfileRules.LaunchTargets(launch))
            if (await Windows.System.Launcher.LaunchUriAsync(new Uri(target))) return true;
        return false;
    }
    private void ClearPendingHashAcquisition(int slot)
    {
        if (pendingManagedSlot != slot || pendingManagedBinding != profiles.Profiles[slot].Binding) return;
        pendingManagedLaunch = null; pendingManagedSlot = -1; pendingManagedBinding = "";
        RefreshUiState();
    }
    private async Task CompleteManagedAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot;
        if (pendingManagedLaunch == null || pendingManagedSlot != slot || pendingManagedBinding != profiles.Profiles[slot].Binding)
            throw new ProfileEditException("Для этого профиля нет ожидающего действия. Обновите доступ или импортируйте выданную ссылку.");
        if (pendingManagedLaunch.CompletionKey.Length == 0) throw new ProfileEditException("Сервис не выдал способ получения результата. Импортируйте ссылку после завершения действия.");
        var result = await ManagedCallAsync(token => managed.CompleteAsync(slot, pendingManagedLaunch, token));
        if (result == "pending") { notice.Text = "Хеши ещё не готовы. Завершите получение в открытом окне ВК или браузере, затем нажмите «Проверить готовность». Новое получение не запускалось."; return; }
        pendingManagedLaunch = null;
        if (result == "unavailable") { notice.Text = "Результат больше недоступен. Обновите доступ."; return; }
        ReloadAfterManaged(); NavigateTo("Подключение"); ShowSuccess("ВК-хеши сохранены в этом профиле. Теперь можно нажать «Подключить».");
    }
    private async Task<bool> TryCompleteReturnedActionAsync(string value)
    {
        _ = RemoteDocuments.ActivationDocument(value); // A callback is only a wake-up signal.
        if (pendingManagedLaunch is not { CompletionKey.Length: > 0 } launch || pendingManagedSlot is < 0 or > 2 ||
            launch.CompletionExpires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            profiles.Profiles[pendingManagedSlot].Binding != pendingManagedBinding) return false;
        int slot = pendingManagedSlot;
        if (!await EnsureSavedForManagedAsync()) return true;
        notice.Text = "Получаем готовые ВК-хеши для «" + profiles.Profiles[slot].DisplayName + "»…";
        // Do not fetch the callback's opaque URL as a new activation. Resolve
        // the already authorized completion and verify its binding normally.
        var result = await ManagedCallAsync(token => managed.CompleteAsync(slot, launch, token));
        if (result == "pending")
        { notice.Text = "ВК ещё передаёт результат. Подождите немного и нажмите «Проверить готовность» в этом профиле. Новое получение не запускается."; return true; }
        pendingManagedLaunch = null;
        if (result == "unavailable")
        { notice.Text = "Результат этого получения больше недоступен. Откройте «Настроить ВК-хеши», чтобы выбрать способ заново."; return true; }
        ReloadAfterManaged();
        if (profiles.SelectedSlot != slot) await SelectSlotAsync(slot);
        RememberReturnedDocument(RemoteDocuments.ActivationDocument(value).AbsoluteUri, profiles.Profiles[slot].Binding);
        NavigateTo("Подключение"); ShowSuccess("ВК-хеши сохранены в профиле «" + profiles.Profiles[slot].DisplayName + "». Нажмите «Подключить».");
        return true;
    }
    private async Task ForgetManagedAsync()
    {
        int slot = profiles.SelectedSlot;
        if (!profiles.Profiles[slot].Managed) throw new ProfileEditException("Выберите управляемый профиль.");
        if (!await ConfirmAsync("Удалить локальный профиль?", "Подключение и его настройки будут удалены с этого компьютера. Доступ на сервисе останется. Для повторного добавления может потребоваться новая ссылка или восстановление через сервис.", "Удалить локально")) return;
        await RemoveVkProfileAsync(slot);
        managed.Forget(slot); pendingManagedLaunch = recoveryLaunch = null; ReloadAfterManaged(); notice.Text = "Профиль удалён с этого компьютера.";
    }
    private void ShowRemoteFailure(RemoteRequestException error)
    {
        var p = profiles.Profiles[profiles.SelectedSlot];
        if (error.Authoritative) { managedStatuses.Remove(p.Binding); managedStatusCheckedAt.Remove(p.Binding); }
        else if (p.Managed) managedStatusErrors[p.Binding] = "Последняя попытка обновить доступ не удалась. Сведения ниже сохранены после предыдущей успешной проверки.";
        recoveryLaunch = error.Presentation?.Action;
        recoverySlot = profiles.SelectedSlot; recoveryBinding = p.Binding;
        var clean = ManagedProfiles.Redaction(p);
        notice.Text = !string.IsNullOrEmpty(error.Presentation?.Message) ? clean.Clean(error.Presentation.Message) : error.Message;
        if (!dirty) { try { ReloadAfterManaged(); } catch { } }
        if (recoveryLaunch != null && notification != null)
            notification.ActionButton = Button(clean.Clean(error.Presentation!.Label), RecoveryManagedAsync, "Открыть действие восстановления, предложенное сервисом. Подтверждения выполняются на открытой странице.", operation: "Открыть действие восстановления");
        else if (p.Managed) SetCorrection(new("Открыть доступ и хеши", "Доступ и хеши"), profiles.SelectedSlot);
    }
    private async Task RecoveryManagedAsync()
    {
        if (!HasManagedRecovery()) throw new ProfileEditException("Для выбранного профиля нет действия восстановления. Сначала проверьте его доступ.");
        if (!await OpenManagedLaunchAsync(recoveryLaunch!)) throw new ProfileEditException("Не удалось открыть браузер.");
        notice.Text = "Действие восстановления открыто в браузере.";
    }
    private void LoadManagedActions(Profile p)
    {
        var clean = ManagedProfiles.Redaction(p);
        if (cachedActionButton != null) cachedActionButton.Content = p.Managed && p.CachedAction.Available ? clean.Clean(p.CachedAction.Label) : "Действие при потере связи";
        if (cachedActionButton != null) cachedActionButton.Visibility = p.Managed && p.CachedAction.Available ? Visibility.Visible : Visibility.Collapsed;
        remoteProfileActions.Children.Clear();
        if (p.Managed && p.CachedAction.Available)
            foreach (string block in PresentationText.Blocks(clean.CleanPresentation(p.CachedAction.Message)))
                remoteProfileActions.Children.Add(Paragraph(block));
        if (cachedActionButton != null && p.CachedAction.Available) Help(cachedActionButton, clean.Clean(p.CachedAction.Message));
        RefreshManagedActionControls();
    }
    private async Task CachedManagedAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot; var selection = managed.CachedAction(slot); var action = selection.Action;
        var clean = ManagedProfiles.Redaction(profiles.Profiles[slot]);
        if (await Dialog(clean.Clean(action.Title.Length > 0 ? action.Title : "Действие при потере связи"),
            CachedActionContent(action, clean), clean.Clean(action.Label)).ShowAsync() != ContentDialogResult.Primary) return;
        managed.ValidateCachedAction(slot, selection);
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText(action.Payload);
        if (!Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false }))
            throw new ProfileEditException("Буфер обмена недоступен. Действие не открыто.");
        managed.ValidateCachedAction(slot, selection);
        if (!await OpenManagedLaunchAsync(new() { Url = action.Url, Fallback = action.Fallback }))
            throw new ProfileEditException("Данные скопированы, но браузер не открылся. Повторите действие после проверки браузера.");
        notice.Text = clean.Clean(action.CopiedMessage.Length > 0 ? action.CopiedMessage : "Данные скопированы. Продолжите на открытой странице.");
    }
    private async Task SubmitExchangeAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot; var selection = managed.SelectExchange(slot);
        if (!selection.Exchange.SubmitAvailable) throw new ProfileEditException("Сервис не разрешил передачу значений этого профиля.");
        var field = new SecretBox { Header = "ВК-хеши или ссылки звонков", MaxLength = 4096, Password = profiles.Profiles[slot].Connection.Hashes };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Paragraph("Вставьте до четырёх хешей или ссылок ВК Звонков. Этот набор заменит ранее переданный сервису. Чтобы передать пустой набор, очистите поле.")); panel.Children.Add(field);
        var dialog = Dialog("Передать ВК-хеши сервису", panel, "Передать");
        ValidateForm(dialog, () =>
        {
            if (string.IsNullOrWhiteSpace(field.Password)) return;
            string? normalized = VkHashes.Normalize(field.Password);
            if (string.IsNullOrEmpty(normalized) || normalized.Split(',').Length > 4)
                throw new ProfileEditException("Введите до четырёх корректных ВК-хешей или ссылок звонков. Чтобы передать пустой набор, очистите поле.");
        });
        string values;
        try { if (await dialog.ShowAsync() != ContentDialogResult.Primary) return; values = field.Password; }
        finally { field.Password = ""; }
        if (string.IsNullOrWhiteSpace(values) && !await ConfirmAsync("Передать пустой набор?", "Сервис получит пустой набор вместо всех ранее переданных значений.", "Передать пустой")) return;
        await ManagedCallAsync(token => managed.SubmitAsync(slot, values, token, selection)); ReloadAfterManaged();
        notice.Text = "Хеши переданы сервису. Для изменения этого подключения примените предложенное обновление.";
    }
    private async Task InvokeExchangeAsync()
    {
        if (!await EnsureSavedForManagedAsync()) return;
        int slot = profiles.SelectedSlot; var selection = managed.SelectExchange(slot);
        if (!selection.Exchange.ActionAvailable) throw new ProfileEditException("Сервис не предлагает действие обмена для этого профиля.");
        var clean = ManagedProfiles.Redaction(profiles.Profiles[slot]);
        if (await Dialog(clean.Clean(selection.Exchange.Label),
            ManagedActionContent(profiles.Profiles[slot], selection.Exchange.Message,
                "Результат сохранится в этом профиле. Работающее подключение изменится после переподключения."), "Получить").ShowAsync() != ContentDialogResult.Primary) return;
        await ManagedCallAsync(token => managed.InvokeAsync(slot, token, selection)); ReloadAfterManaged();
        pendingManagedLaunch = null;
        notice.Text = "Настройки сохранены в этом профиле. Переподключитесь, чтобы начать их использовать.";
    }
}

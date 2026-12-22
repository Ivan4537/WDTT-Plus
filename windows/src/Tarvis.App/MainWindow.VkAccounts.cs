using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;
using Windows.Storage.Streams;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly VkAccounts vkAccounts = new();
    private static readonly string[] VkModeNames = ["Без аккаунта", "С аккаунтом", "Анонимно"];
    private static string VkModeDescription(int mode) => mode switch
    {
        0 => "Гостевое подключение через ВК Teams. Вход в ВК и ВК-хеши не нужны.",
        1 => "Подключение с сохранённым входом ВК и ВК-хешами этого профиля.",
        _ => "ВК ограничил этот способ. Выберите «Без аккаунта» или «С аккаунтом»."
    };
    private readonly ComboBox vkMode = new() { Header = "Звонки ВК", ItemsSource = VkModeNames, SelectedIndex = 0, MinWidth = 210 };
    private readonly TextBlock vkIdentity = Paragraph("");
    private readonly TextBlock vkModeHint = Paragraph("Без аккаунта — ВК Teams. Вход в ВК и ВК-хеши не нужны.");
    private Button? vkAccountButton;
    private Button? hashAccountButton;
    private Task? vkTurnWork;
    private CancellationTokenSource? vkTurnCancellation;
    private string vkTurnIdentity = "";
    private bool vkWarningOpen;
    private readonly VkAccountPowerWarning vkPowerWarning = new();
    private bool vkWorkerPointerActive, vkWorkerKeyActive;

    private FrameworkElement VkModeControls()
    {
        vkAccountButton = Button("Аккаунт ВК", OpenVkAccountAsync);
        Help(vkMode, "Без аккаунта — гостевое подключение через ВК Teams, без входа и хешей. С аккаунтом — сохранённый вход ВК и хеши профиля. Анонимно — прежний способ по ВК-хешам без входа. Сейчас ВК ограничил этот способ.");
        Help(vkAccountButton, "Вход, ВК-хеши и выход только для выбранного профиля.");
        var panel = new StackPanel { Spacing = 8 };
        panel.ChildrenTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection { new Microsoft.UI.Xaml.Media.Animation.RepositionThemeTransition() };
        panel.Children.Add(vkMode); panel.Children.Add(vkModeHint); panel.Children.Add(vkIdentity); panel.Children.Add(vkAccountButton);
        teamsResetButton = Button("Обновить гостевой доступ", async () =>
        {
            if (ConnectionPresentation.CanStopRuntime(snapshot)) throw new ProfileEditException("Сначала отключите соединение.");
            if (!await ConfirmAsync("Обновить гостевой доступ?", "Следующее подключение получит новый гостевой доступ. Вход ВК, хеши и настройки сервера сохранятся.", "Обновить")) return;
            await RemoveTeamsSessionAsync(profiles.SelectedSlot, required: true);
            var candidate = Draft(); candidate.Profiles[candidate.SelectedSlot].TeamsProfileId = Guid.NewGuid().ToString("D"); Commit(candidate); LoadProfile();
        });
        panel.Children.Add(teamsResetButton);
        vkMode.SelectionChanged += async (_, _) =>
        {
            if (loading) return;
            int selected = vkMode.SelectedIndex;
            await RunAsync(async () => { await SetVkModeAsync(selected); }, "Режим ВК");
            LoadProfile();
        };
        return panel;
    }
    private async Task<bool> SetVkModeAsync(int index)
    {
        if (index is < 0 or > 2) throw new ProfileEditException("Выберите режим ВК.");
        if (ConnectionPresentation.CanStopRuntime(snapshot)) throw new ProfileEditException("Сначала отключите соединение, чтобы сменить режим ВК.");
        var old = profiles.Profiles[profiles.SelectedSlot];
        if (index == 1 && !old.VkAccountNoticeShown &&
            !await ConfirmAsync("Использовать аккаунт ВК?", VkAccountPolicy.RiskNotice, "Использовать")) return false;
        var candidate = ProfileEdits.SelectVkMode(Draft(), index);
        Commit(candidate); return true;
    }
    private Button? teamsResetButton;
    private bool VkOwner(int slot, string scope)
    {
        if (closing || exitPending || !vaultAvailable || profiles.Profiles[slot].VkAccountId.Length == 0) return false;
        try
        {
            if (VkAccountPolicy.Scope(profiles, slot) != scope) return false;
            var saved = vault.Load();
            return saved.DeviceId == profiles.DeviceId && VkAccountPolicy.Scope(saved, slot) == scope;
        }
        catch { return false; }
    }
    private VkAccountRuntime SelectedVkAccount()
    {
        int slot = profiles.SelectedSlot;
        if (profiles.Profiles[slot].VkAccountId.Length == 0)
        { var candidate = Draft(); candidate.Profiles[slot].VkAccountId = Guid.NewGuid().ToString("D"); Commit(candidate); }
        return vkAccounts.Get(profiles, slot);
    }
    private void RefreshVkMode()
    {
        if (vkAccountButton == null || closing || exitPending) return;
        var p = profiles.Profiles[profiles.SelectedSlot]; bool account = p.VkAuthorized, teams = p.VkTeams;
        if (hashAccountButton != null) {
            hashAccountButton.Visibility = account ? Visibility.Visible : Visibility.Collapsed;
            hashAccountButton.IsEnabled = !busy;
        }
        bool previous = loading; loading = true; vkMode.SelectedIndex = teams ? 0 : account ? 1 : 2; loading = previous;
        vkMode.IsEnabled = !busy && !ConnectionPresentation.CanStopRuntime(snapshot);
        vkCalls.IsEnabled = !busy && !account && !teams; vkCalls.Visibility = account || teams ? Visibility.Collapsed : Visibility.Visible;
        captchaMode.Visibility = captchaExplanation.Visibility = hashFallback.Visibility = teams ? Visibility.Collapsed : Visibility.Visible;
        if (profileHashSettings != null) profileHashSettings.Visibility = teams ? Visibility.Collapsed : Visibility.Visible;
        foreach (var controls in hashCheckPanels) controls.Visibility = teams ? Visibility.Collapsed : Visibility.Visible;
        if (teamsResetButton != null)
        {
            teamsResetButton.Visibility = teams ? Visibility.Visible : Visibility.Collapsed;
            teamsResetButton.IsEnabled = !busy && uiServiceAvailable && snapshot != null && !ConnectionPresentation.CanStopRuntime(snapshot);
        }
        vkModeHint.Text = VkModeDescription(teams ? 0 : account ? 1 : 2);
        vkAccountButton.Visibility = vkIdentity.Visibility = account ? Visibility.Visible : Visibility.Collapsed;
        vkModeHint.Visibility = Visibility.Visible;
        vkAccountButton.IsEnabled = !busy;
        vkIdentity.Text = "";
        if (account && p.VkAccountId.Length > 0)
            try
            {
                var view = vkAccounts.Get(profiles, p.Slot).View; vkIdentity.Text = view.Uid > 0 ? view.Name : "Аккаунт не подключён";
                vkAccountButton.Content = view.Uid <= 0 ? "Войти в ВК" : p.Connection.Hashes.Length == 0 ? "Получить ВК-хеши" : "Аккаунт и хеши";
            }
            catch (VkAccountException e) { vkIdentity.Text = VkAccountPolicy.Message(e.Code); }
    }
    private void WireVkWorkerWarning()
    {
        void finish() => DispatcherQueue.TryEnqueue(async () =>
        {
            if (vkWorkerPointerActive || vkWorkerKeyActive || closing) return;
            if (vkPowerWarning.Finish(workers.Value)) await WarnVkWorkersAsync();
        });
        workers.ValueChanged += (_, e) =>
        {
            ProfileFieldsChanged();
            if (loading) { vkPowerWarning.Reset(); return; }
            vkPowerWarning.Change(e.OldValue); finish();
        };
        workers.AddHandler(UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => vkWorkerPointerActive = true), true);
        var released = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => { vkWorkerPointerActive = false; finish(); });
        workers.AddHandler(UIElement.PointerReleasedEvent, released, true);
        workers.AddHandler(UIElement.PointerCanceledEvent, released, true);
        workers.AddHandler(UIElement.PointerCaptureLostEvent, released, true);
        workers.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Up or
                Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Home or Windows.System.VirtualKey.End or
                Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.PageDown) vkWorkerKeyActive = true;
        }), true);
        workers.AddHandler(UIElement.KeyUpEvent,
            new Microsoft.UI.Xaml.Input.KeyEventHandler((_, _) => { vkWorkerKeyActive = false; finish(); }), true);
        workers.LostFocus += (_, _) => { vkWorkerPointerActive = vkWorkerKeyActive = false; finish(); };
    }
    private async Task WarnVkWorkersAsync()
    {
        int slot = profiles.SelectedSlot; var p = profiles.Profiles[slot];
        if (loading || busy || vkWarningOpen || !p.VkAuthorized) return;
        vkWarningOpen = true;
        try
        {
            await Dialog("Большое количество потоков", new InfoBar { IsOpen = true, IsClosable = false,
                Severity = InfoBarSeverity.Warning, Message = "При работе с аккаунтом ВК используйте больше 18 потоков с осторожностью: нагрузка и число запросов возрастают." }).ShowAsync();
        }
        finally { vkWarningOpen = false; }
    }
    private void StartVkTurnWork(ServiceSnapshot current)
    {
        string identity = $"{current.InstanceId}:{current.Generation}";
        if (vkTurnIdentity != identity) { vkTurnCancellation?.Cancel(); vkTurnIdentity = identity; }
        if (current.PendingVkRequests == 0 || vkTurnWork is { IsCompleted: false }) return;
        vkTurnCancellation?.Dispose(); vkTurnCancellation = new();
        vkTurnWork = AnswerVkTurnAsync(identity, vkTurnCancellation.Token);
    }
    private async Task AnswerVkTurnAsync(string identity, CancellationToken token)
    {
        try
        {
            var response = await client.CallAsync(new() { Operation = "vk_turn" }, token);
            if (response.VkTurn is not { } prompt || identity != vkTurnIdentity || prompt.Slot is < 0 or > 2) return;
            object payload;
            try
            {
                var p = profiles.Profiles[prompt.Slot];
                if (!p.VkAuthorized || !VkOwner(prompt.Slot, prompt.Scope)) throw new VkAccountException("PROFILE_CHANGED");
                string hash = VkHashes.Normalize(prompt.Hash) ?? throw new VkAccountException("PROFILE_CHANGED");
                if (hash.Length == 0 || hash.Contains(',') || VkTurnQueue.Digest(hash) != prompt.HashDigest) throw new VkAccountException("PROFILE_CHANGED");
                var actor = vkAccounts.Get(profiles, prompt.Slot);
                var credentials = await actor.CredentialsAsync(hash, prompt.Group, prompt.Kind == "check", token);
                payload = credentials;
                if (!VkOwner(prompt.Slot, prompt.Scope) || !profiles.Profiles[prompt.Slot].VkAuthorized) throw new VkAccountException("PROFILE_CHANGED");
                if (credentials.SessionRecovered && identity == vkTurnIdentity && !token.IsCancellationRequested)
                    journalHistory.AddAction(prompt.Slot, "info", "Сессия звонков ВК восстановлена автоматически. Вход и ВК-хеши сохранены.");
            }
            catch (VkAccountException e) { payload = new { code = e.Code }; }
            if (identity != vkTurnIdentity || token.IsCancellationRequested) return;
            await client.CallAsync(new() { Operation = "vk_turn_result", VkTurn = new() { InstanceId = prompt.InstanceId, Generation = prompt.Generation,
                RequestId = prompt.RequestId, Payload = VkTurnQueue.Encode(payload) } }, token);
            RefreshVkMode();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Service generation/network may have changed; never repeat an account mutation here. */ }
    }
    private async Task OpenVkAccountAsync()
    {
        if (dirty) SaveProfile();
        int slot = profiles.SelectedSlot; var actor = SelectedVkAccount(); string scope = VkAccountPolicy.Scope(profiles, slot);
        await actor.OpenMenuAsync();
        while (VkOwner(slot, scope) && profiles.SelectedSlot == slot)
        {
            var view = actor.View; var panel = new StackPanel { Spacing = 16 }; string action = "";
            string[] current = (VkHashes.Normalize(profiles.Profiles[slot].Connection.Hashes) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var avatar = new PersonPicture { Width = 48, Height = 48 };
            identity.Children.Add(avatar); var names = new StackPanel { Spacing = 2 };
            names.Children.Add(InformationHeading(view.Uid > 0 ? view.Name : "Аккаунт не подключён"));
            names.Children.Add(Paragraph(profiles.Profiles[slot].DisplayName)); identity.Children.Add(names); panel.Children.Add(identity);
            panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Title = "Важно", Message = VkAccountPolicy.RiskNotice });
            ContentDialog? dialog = null;
            Button choose(string text, string value, bool accent = false)
            {
                var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 40, Padding = new Thickness(12, 8, 12, 8) };
                if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                button.Click += (_, _) => { action = value; dialog?.Hide(); }; return button;
            }
            if (view.Status.Length > 0 && view.Status != "LOGIN_REQUIRED") panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false,
                Severity = InfoBarSeverity.Error, Title = view.CreationBlocked ? "Получение хешей приостановлено" : "Не удалось продолжить", Message = VkAccountPolicy.Message(view.Status) });
            if (view.Status == "LOGOUT_PENDING") panel.Children.Add(choose("Завершить выход", "logout"));
            else
            {
                if (view.Uid == 0) panel.Children.Add(choose("Войти в ВК", "login", true));
                else if (VkAccountPolicy.AccessCodes.Contains(view.Status) || view.AccessIssue == "WEB_LOGIN_REQUIRED")
                    panel.Children.Add(choose("Подтвердить доступ ВК", "refresh"));
                if (view.Uid > 0 && VkAccountPolicy.AccountRecoveryRequired(view.Status))
                {
                    var recovery = choose("Проверить вход ВК", "login");
                    panel.Children.Add(recovery);
                    panel.Children.Add(Paragraph("Откроется официальная страница ВК. Выходить из аккаунта и удалять хеши не нужно."));
                }
                panel.Children.Add(InformationHeading($"ВК-хеши профиля: {current.Length} из 4"));
                if (CurrentHashResults() && snapshot?.State == "hash_check_complete") panel.Children.Add(Paragraph($"Соединение с ВК подтверждено: {snapshot.HashChecks!.Count(x => x.State == "ok")} из {current.Length}."));
                var checkButton = choose("Проверить ВК-хеши", "check"); checkButton.IsEnabled = current.Length > 0; panel.Children.Add(checkButton);
                if (view.Hashes.Length > 0 && !current.ToHashSet(StringComparer.Ordinal).SetEquals(view.Hashes))
                {
                    panel.Children.Add(Paragraph($"Готово к применению: {view.Hashes.Length} из 4." + (view.Hashes.Length < 4 ? " Можно использовать неполный набор." : "")));
                    panel.Children.Add(choose($"Применить ВК-хеши ({view.Hashes.Length})", "apply", true));
                }
                if (view.Uid > 0)
                {
                    // Existing manual/managed hashes count too; a nonempty profile
                    // never silently causes four more calls to be created.
                    if (!view.CreationBlocked)
                    {
                        if (view.Hashes.Length is > 0 and < 4 || current.Length == 0 && view.Hashes.Length == 0)
                            panel.Children.Add(choose($"Получить недостающие ВК-хеши ({4 - view.Hashes.Length})", "create"));
                        if (current.Length > 0 || view.Hashes.Length == 4)
                            panel.Children.Add(choose("Получить другой набор", "replace"));
                    }
                    if (view.RenewalPending) panel.Children.Add(choose("Разрешить повторное подключение", "renew"));
                    if (view.CreationBlocked) panel.Children.Add(choose("Продолжить получение", "unknown"));
                    panel.Children.Add(Details("Управление аккаунтом", choose("Обновить данные аккаунта", "refresh"), choose("Выйти из ВК в этом профиле", "logout")));
                }
                if (actor.Challenge != null) panel.Children.Add(choose("Пройти проверку ВК", "challenge"));
            }
            panel.Children.Add(Details("Как это работает", Paragraph("Вход и ВК-хеши сохраняются при отключении, смене сети и перезапуске. Обновление доступа выполняется по вашему действию. Существующие хеши можно оставить. Проверка не создаёт звонки и не передаёт трафик VPN.")));
            dialog = Dialog("Аккаунт ВК", panel, preferredWidth: 560);
            // Avatar download is deliberately independent of login completion.
            // Render already saved bytes when the actor publishes them; no new
            // provider request and no window rebuild are needed.
            bool avatarOpen = true; long avatarRevision = 0;
            string? displayedAvatar = null;
            async Task RenderAvatarAsync()
            {
                if (!avatarOpen || !VkOwner(slot, scope) || profiles.SelectedSlot != slot) return;
                var latest = actor.View;
                string source = latest.Uid == view.Uid && latest.Status != "LOGOUT_PENDING" ? latest.Avatar : "";
                if (displayedAvatar == source) return;
                displayedAvatar = source; long revision = ++avatarRevision;
                avatar.ProfilePicture = null;
                if (source.Length == 0) return;
                try
                {
                    byte[] bytes = Convert.FromBase64String(source);
                    if (!VkAvatarImage.Valid(bytes)) return;
                    using var memory = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(memory))
                    { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
                    memory.Seek(0);
                    var bitmap = new BitmapImage { DecodePixelWidth = 96, DecodePixelHeight = 96 };
                    await bitmap.SetSourceAsync(memory);
                    if (avatarOpen && revision == avatarRevision && VkOwner(slot, scope) &&
                        profiles.SelectedSlot == slot && actor.View.Uid == view.Uid && actor.View.Avatar == source && actor.View.Status != "LOGOUT_PENDING")
                        avatar.ProfilePicture = bitmap;
                }
                catch { /* Missing/invalid local picture keeps the existing placeholder. */ }
            }
            void AvatarChanged() => DispatcherQueue.TryEnqueue(async () => await RenderAvatarAsync());
            actor.Changed += AvatarChanged;
            try
            {
                AvatarChanged();
                await dialog.ShowAsync();
            }
            finally { avatarOpen = false; avatarRevision++; actor.Changed -= AvatarChanged; }
            if (!VkOwner(slot, scope) || action.Length == 0) break;
            try
            {
                switch (action)
                {
                    case "login": await ShowVkLoginAsync(actor, slot, scope); break;
                    case "refresh":
                        try { await ShowVkLoginAsync(actor, slot, scope, refresh: actor.View.AccessIssue != "WEB_LOGIN_REQUIRED"); }
                        catch (VkAccountException e) when (e.Code is "LOGIN_REQUIRED" or "WEB_LOGIN_REQUIRED" or "SESSION_EXPIRED")
                        {
                            if (await ConfirmAsync("ВК просит подтвердить вход", "Обновить доступ из сохранённого входа не удалось. Открыть официальную страницу входа? ВК-хеши сохранятся.", "Открыть вход"))
                                await ShowVkLoginAsync(actor, slot, scope);
                        }
                        break;
                    case "challenge": await ShowVkLoginAsync(actor, slot, scope, challenge: true); break;
                    case "apply":
                        if (!VkOwner(slot, scope)) break;
                        if (profiles.Profiles[slot].Managed) { await ManagedCallAsync(async ct => { await managed.SetLocalHashesAsync(slot, string.Join(',', actor.View.Hashes), ct, browserScope: scope); return true; }); profiles = vault.Load(); RefreshProfiles(); }
                        else { var candidate = ProfileEdits.Clone(profiles); candidate.Profiles[slot].Connection.Hashes = string.Join(',', actor.View.Hashes); Commit(candidate); }
                        ClearPendingHashAcquisition(slot);
                        ShowSuccess("ВК-хеши применены к этому профилю."); break;
                    case "check":
                        if (profiles.Profiles[slot].Connection.Hashes.Length == 0) throw new ProfileEditException("Сначала добавьте ВК-хеши в профиль.");
                        await CheckHashesAsync(); NavigateTo("Параметры профиля"); return;
                    case "create":
                    case "replace":
                    case "unknown":
                        bool resumeUnknown = action == "unknown";
                        bool replace = action == "replace";
                        string creationNotice = resumeUnknown
                            ? "Ответ на прошлый запрос не получен. Он мог создать звонок без сохранённого хеша. Продолжение может создать дополнительный звонок. Полученные хеши сохранятся; приложение запросит только недостающие. Обе попытки учитываются в лимите 8 запросов в час."
                            : replace ? "Будет создан новый набор до четырёх звонков. Прежние хеши профиля останутся до нажатия «Применить». За час допускается до 8 запросов создания."
                            : "Будут созданы только недостающие звонки, до четырёх. Запросы выполняются с паузой; за час допускается до 8 запросов.";
                        if (!await ConfirmAsync(resumeUnknown ? "Продолжить получение?" : "Получить ВК-хеши?", creationNotice, resumeUnknown ? "Продолжить получение" : "Получить")) break;
                        if (actor.View.AccessIssue.Length > 0)
                        {
                            if (!await ConfirmAsync("Доступ ВК", "Для получения новых хешей нужно обновить доступ, используя сохранённый вход. Уже полученные хеши сохранятся.", "Обновить и продолжить")) break;
                            await ShowVkLoginAsync(actor, slot, scope, refresh: actor.View.AccessIssue != "WEB_LOGIN_REQUIRED");
                            if (actor.View.AccessIssue.Length > 0) break;
                        }
                        await actor.CreateCallsAsync(() => VkOwner(slot, scope) && profiles.SelectedSlot == slot && AppWindow.IsVisible && !closing, replace, resumeUnknown: resumeUnknown); break;
                    case "renew":
                        if (await ConfirmAsync("Повторить подключение после обрыва?", "Ответ на получение технической сессии потерян. При следующем подключении приложение сможет запросить её заново. Рабочие сессии, вход и ВК-хеши сохранятся; новые звонки не создаются.", "Разрешить повтор")) await actor.AllowRenewalAsync(); break;
                    case "logout": await LogoutVkAsync(actor, slot, scope); break;
                }
            }
            catch (VkAccountException e)
            {
                if (!VkOwner(slot, scope)) return;
                string message = VkAccountPolicy.Message(e.Code);
                if (action is "create" or "replace" or "unknown")
                {
                    int count = actor.View.Hashes.Length;
                    if (count > 0) message += $"\n\nПолучено ВК-хешей: {count} из 4. Их можно применить и использовать для подключения.";
                    if (actor.View.CreationBlocked) message += "\n\nОтвет на последнюю попытку не получен. Доступные хеши можно применить, а продолжение запустить отдельной кнопкой.";
                }
                await Dialog("Аккаунт ВК", Paragraph(message)).ShowAsync();
            }
            RefreshVkMode();
        }
    }
    private async Task StopVkProfileAsync(int slot, bool includeGuest = false)
    {
        if (PipeClient.IsServiceStopped() || PipeClient.IsConfiguredForAnotherUser()) return;
        var latest = await client.CallAsync(new());
        if (!latest.Ok || latest.Snapshot == null) throw new ProfileEditException("Не удалось подтвердить остановку. Выход из ВК не выполнен.");
        if (latest.Snapshot.Slot != slot || !(latest.Snapshot.VkAuthorized || includeGuest && latest.Snapshot.VkTeams) || !ConnectionPresentation.CanStopRuntime(latest.Snapshot)) return;
        var reply = await connectionCommands.SendAsync(new() { Operation = "disconnect_current", ExpectedRuntime = new(latest.Snapshot.InstanceId, latest.Snapshot.Generation) });
        Update(reply);
        if (!reply.Ok || reply.Snapshot == null || reply.Snapshot.Slot == slot && ConnectionPresentation.CanStopRuntime(reply.Snapshot))
            throw new ProfileEditException("Подключение ещё не остановлено. Сохранённый вход ВК не удалён.");
    }
    private async Task LogoutVkAsync(VkAccountRuntime actor, int slot, string scope, bool confirmed = false)
    {
        if (!confirmed && !await ConfirmAsync("Выйти из ВК?", "Подключение этого профиля будет остановлено. Локальный вход и аватар будут удалены; ВК-хеши профиля сохранятся. Другие профили не изменятся.", "Выйти")) return;
        if (!VkOwner(slot, scope)) return;
        // Fence new credential requests immediately; retain the encrypted session
        // until stop is confirmed. An interrupted exit resumes from its marker.
        actor.BeginLogout(); vkTurnCancellation?.Cancel();
        await StopVkProfileAsync(slot); await actor.FinishLogoutAsync();
        await ClearVkBrowserAsync(scope); actor.CompleteLogout(); RefreshVkMode();
    }
    private async Task RemoveTeamsSessionAsync(int slot, bool required = false)
    {
        var p = profiles.Profiles[slot];
        if (p.TeamsProfileId.Length == 0) return;
        if (!uiServiceAvailable)
        {
            if (required) throw new ProfileEditException("Служба подключения недоступна. Дождитесь её запуска и повторите обновление гостевого доступа.");
            return;
        }
        var reply = await client.CallAsync(new() { Operation = "teams_reset", Teams = new(profiles.DeviceId, slot, p.TeamsProfileId) });
        if (!reply.Ok) throw new ProfileEditException("Не удалось подтвердить очистку гостевого доступа. Сначала отключите соединение и повторите действие.");
    }
    private async Task RemoveVkProfileAsync(int slot)
    {
        await StopVkProfileAsync(slot, includeGuest: true);
        await RemoveTeamsSessionAsync(slot);
        if (profiles.Profiles[slot].VkAccountId.Length == 0) return;
        string scope = VkAccountPolicy.Scope(profiles, slot);
        await LogoutVkAsync(vkAccounts.Get(profiles, slot), slot, scope, confirmed: true);
    }
}

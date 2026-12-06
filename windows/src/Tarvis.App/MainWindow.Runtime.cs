using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox experiment = new() { Header = "Совместимость транспорта", ItemsSource = new[] { "auto", "standard", "uplink" }, SelectedIndex = 0 };
    private readonly ComboBox fingerprint = new() { Header = "TLS-профиль", ItemsSource = new[] { "firefox", "chrome", "safari", "ios", "android" }, SelectedIndex = 0 };
    private readonly CheckBox hashFallback = new() { Content = "Остальные VK-хеши — резерв групп" };
    private readonly CheckBox configFirst = new() { Content = "Сначала получить конфигурацию сервера" };
    private readonly CheckBox vkCalls = new() { Content = "Быстрые ВК-звонки" };
    private readonly ComboBox captchaMode = new() { Header = "Решение CAPTCHA", ItemsSource = new[] { "Автоматически с ручным резервом", "Только вручную", "Автоматически (RJS)" }, SelectedIndex = 0 };
    private readonly CheckBox proxyUdp = new() { Content = "SOCKS UDP (в auto всегда включён)" };
    private readonly CheckBox proxyAuth = new() { Content = "Требовать логин и пароль прокси" };
    private readonly TextBox proxyUser = new() { Header = "Логин прокси" };
    private readonly SecretBox proxyPassword = new() { Header = "Пароль прокси" };
    private readonly TextBlock workerLimit = Paragraph("");
    private readonly TextBlock runtimeDetails = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly ComboBox logLevel = new() { Header = "Уровень журнала", ItemsSource = new[] { "Все", "Предупреждения и ошибки", "Информация", "Предупреждения", "Ошибки" }, SelectedIndex = 0 };
    private void WireAdvancedFields()
    {
        foreach (var field in new[] { experiment, fingerprint, captchaMode }) field.SelectionChanged += (_, _) => { ProfileFieldsChanged(); };
        foreach (var field in new[] { hashFallback, configFirst, proxyUdp, proxyAuth, vkCalls })
        {
            field.Checked += (_, _) => { ProfileFieldsChanged(); };
            field.Unchecked += (_, _) => { ProfileFieldsChanged(); };
        }
        proxyUser.TextChanged += (_, _) => { ProfileFieldsChanged(); };
        proxyPassword.PasswordChanged += (_, _) => { ProfileFieldsChanged(); };
        proxyAuth.Checked += (_, _) => RefreshUiState(); proxyAuth.Unchecked += (_, _) => RefreshUiState();
        logLevel.SelectionChanged += (_, _) => RefreshLogs();
        Help(vkCalls, "Дополнительный способ анонимного подключения. При отказе используется основная цепочка. В режиме «С аккаунтом» отключён.");
    }
    private void LoadAdvancedSettings(Profile p)
    {
        experiment.SelectedItem = p.Options.Experiment; fingerprint.SelectedItem = p.Options.Fingerprint;
        hashFallback.IsChecked = p.Options.HashFallback; configFirst.IsChecked = p.Options.ConfigFirstStart;
        vkCalls.IsChecked = p.Options.VkCallsPreflight; captchaMode.SelectedIndex = p.Options.CaptchaMode switch { "wv" => 1, "rjs" => 2, _ => 0 };
        proxyUdp.IsChecked = p.Options.ProxyUdp; proxyAuth.IsChecked = p.Options.ProxyAuthentication;
        proxyUser.Text = p.Options.ProxyUsername; proxyPassword.Password = p.Options.ProxyPassword;
        proxyAccess.SelectedIndex = p.Options.ProxyAccess switch { "lan" => 1, "both" => 2, _ => 0 };
        proxyInterfaceId = p.Options.ProxyInterface; RefreshProxyNetworks();
        vpnSharingChoiceRevision++;
        vpnSharingMobileSelection = VpnSharingPolicy.MobileTarget(p.Options.VpnSharingInterface) != null;
        mobileHostVpn.IsOn = p.Options.MobileUseHostVpn;
        vpnSharingToggle.IsOn = p.Options.VpnSharing; vpnSharingInterfaceId = VpnSharingPolicy.MobileTarget(p.Options.VpnSharingInterface)?.ToString("D") ?? p.Options.VpnSharingInterface; RefreshVpnSharingNetworks();
        workerLimit.Text = $"От 9 до {workers.Maximum:0} потоков, шаг 9.";
    }
    private static Slider WorkerSlider(int value)
    {
        var slider = new Slider { Minimum = 9, Maximum = 108, StepFrequency = 9, SmallChange = 9, LargeChange = 9,
            SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues, IsThumbToolTipEnabled = true };
        AutomationProperties.SetName(slider, "Количество потоков");
        slider.ValueChanged += (_, _) => UpdateWorkerLabel(slider);
        slider.Value = value; UpdateWorkerLabel(slider);
        return slider;
    }
    private static void UpdateWorkerLabel(Slider slider)
    {
        slider.Header = $"Количество потоков: {slider.Value:0}";
        AutomationProperties.SetHelpText(slider, $"От 9 до {slider.Maximum:0} потоков с шагом 9. Используйте стрелки для изменения.");
    }
    private string lastNotifiedTraffic="";
    private void RefreshConnectionNotice(ServiceSnapshot value, bool ok, string code, bool connectionReply)
    {
        string trafficKey=$"{value.InstanceId}:{value.Generation}:{value.TrafficStatus}";
        if (value.State is "vpn_ready" or "proxy_ready" && TrafficAvailability.Blocked(value.TrafficStatus) && lastNotifiedTraffic != trafficKey) { tray?.NotifyTraffic(value.TrafficStatus); lastNotifiedTraffic=trafficKey; }
        if (value.TrafficStatus is "available" or "") lastNotifiedTraffic="";
        var update = connectionNotices.Update(value, ok, code, requestPending: connectionRequestInFlight && !connectionReply);
        if (update != null) ShowConnectionNotice(update, value.Slot, code);
        NotifyTrayProblem();
    }
    private void ShowConnectionNotice(ConnectionNotice update, int? slot = null, string code = "ok")
    {
        if (update.Code != "ok") code = update.Code;
        var profile = profiles.Profiles[slot is >= 0 and < 3 ? slot.Value : profiles.SelectedSlot];
        renderingConnectionNotice = true;
        try
        {
            if (notification != null) notification.Severity = update.Level switch
            { "error" => InfoBarSeverity.Error, "warning" => InfoBarSeverity.Warning, _ => InfoBarSeverity.Informational };
            notice.Text = ManagedProfiles.Redaction(profile).Clean(update.Text);
            if (update.Text.Length > 0 && update.Level is "error" or "warning")
                SetCorrection(ConnectionCorrections.Runtime(code, snapshot, proxyCheck, profile.Managed), slot is >= 0 and < 3 ? slot.Value : profiles.SelectedSlot);
        }
        finally { renderingConnectionNotice = false; }
    }
    private RuntimeOptions ReadAdvancedSettings() => new()
    {
        Experiment = (string)experiment.SelectedItem, Fingerprint = (string)fingerprint.SelectedItem,
        HashFallback = hashFallback.IsChecked == true, ConfigFirstStart = configFirst.IsChecked == true,
        VkCallsPreflight = vkCalls.IsChecked == true, CaptchaMode = captchaMode.SelectedIndex switch { 1 => "wv", 2 => "rjs", _ => "auto" },
        ProxyUdp = proxyUdp.IsChecked == true, ProxyAuthentication = proxyAuth.IsChecked == true,
        ProxyUsername = proxyUser.Text, ProxyPassword = proxyPassword.Password,
        ProxyAccess = proxyAccess.SelectedIndex switch { 1 => "lan", 2 => "both", _ => "device" }, ProxyInterface = proxyInterfaceId,
        MobileUseHostVpn = mobileHostVpn.IsOn, VpnSharing = vpnSharingToggle.IsOn, VpnSharingInterface = VpnSharingPolicy.SaveSelection(vpnSharingInterfaceId, vpnSharingMobileSelection || MobileVpnSharing.IsWifiDirect(vpnSharingInterfaceId))
    };
    private async Task CopyProfileAsync()
    {
        int source = profiles.SelectedSlot;
        var destinations = Enumerable.Range(0, 3).Where(i => i != source).ToArray();
        var selection = new ComboBox { Header = "Заменить профиль", ItemsSource = destinations.Select(i => profiles.Profiles[i].DisplayName).ToArray(), SelectedIndex = 0 };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(Paragraph("Будут скопированы текущие поля, пароль, ВК-хеши и настройки прокси. Содержимое выбранного назначения будет заменено, включая его локальный SSH-доступ. Вход ВК, гостевая сессия и SSH-доступ исходного профиля не копируются. Соединение заменяемого профиля с входом ВК или гостевым доступом будет остановлено.")); panel.Children.Add(selection);
        var draft = Draft();
        if (await Dialog("Копирование профиля", panel, "Заменить").ShowAsync() != ContentDialogResult.Primary) return;
        int destination = destinations[selection.SelectedIndex];
        await RemoveVkProfileAsync(destination);
        var candidate = ProfileEdits.Copy(draft, source, destination);
        candidate.Profiles[source] = ProfileEdits.Clone(profiles).Profiles[source];
        candidate.SelectedSlot = destination;
        Commit(candidate); notice.Text = "Профиль скопирован. Действующее подключение не изменено.";
    }
    private async Task ClearProfileAsync()
    {
        int slot = profiles.SelectedSlot;
        var candidate = ProfileEdits.Clear(profiles, slot);
        string consequence = (profiles.Profiles[slot].VkAccountId.Length > 0 || profiles.Profiles[slot].VkTeams)
            ? " Локальный вход ВК и гостевой доступ будут удалены; подключение этого профиля будет остановлено."
            : " Действующее подключение продолжит работать до отключения.";
        if (!await ConfirmAsync("Очистить профиль?", "Будут удалены сохранённые параметры, пароль, ВК-хеши и локальный SSH-доступ выбранного профиля." + consequence, "Очистить")) return;
        await RemoveVkProfileAsync(slot);
        Commit(candidate); notice.Text = "Выбранный профиль очищен";
    }
    private async Task CheckHashesAsync()
    {
        using var cancellation = new CancellationTokenSource(); connectionCancellation = cancellation;
        try
        {
        if (!uiServiceAvailable) throw new ProfileEditException("Служба подключения недоступна. Восстановите её через установщик.", "service_unavailable");
        if (profiles.Profiles[profiles.SelectedSlot].VkTeams) throw new ProfileEditException("В режиме «Без аккаунта» ВК-хеши не используются. Проверить работу можно после подключения.");
        if (!HashCheckPresentation.CanStart(snapshot)) throw new ProfileEditException(HashCheckPresentation.Availability(snapshot), "hash_check_busy");
        var candidate = Draft();
        Commit(candidate);
        var start = await ManagedCallAsync(token => managed.PrepareStartAsync(candidate.SelectedSlot, token));
        profiles = vault.Load(); RefreshProfiles();
        hashCheckProfileIdentity = VkHashContext(start.Slot, start.Connection.Hashes, start.VkAuthorized, start.VkAccountScope);
        ShowConnectionNotice(connectionNotices.Begin("Проверяем сохранённые VK-хеши…", snapshot));
        var reply = await connectionCommands.SendAsync(new() { Operation = "check_hashes", Start = start }, cancellation.Token);
        if (!closing && !exitPending) Update(reply);
        }
        finally { connectionCancellation = null; }
    }
    private Button? hashCheckButton;
    private readonly TextBlock hashCheckHint = Paragraph("");
    private readonly StackPanel hashCheckResults = new() { Spacing = 8 };
    private string hashCheckViewKey = "";
    private readonly List<FrameworkElement> hashCheckPanels = [];
    private FrameworkElement HashCheckControls()
    {
        hashCheckButton = Button("Проверить ВК-хеши", CheckHashesAsync);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(hashCheckHint); panel.Children.Add(hashCheckButton); panel.Children.Add(hashCheckResults); hashCheckPanels.Add(panel);
        return panel;
    }
    private async Task ProbeAsync()
    {
        if (!uiServiceAvailable || snapshot?.State is not ("vpn_ready" or "proxy_ready"))
            throw new ProfileEditException("Сначала подключите VPN или прокси и дождитесь готовности. Проверяется действующее подключение, а не настройки в форме.", "probe_not_ready");
        notice.Text = "Проверяются DNS, маршруты и HTTPS для VPN, либо HTTPS для прокси. Ожидание — до 10 секунд; отключение прервёт проверку.";
        var response = await client.CallAsync(new() { Operation = "probe" });
        Update(response);
        if (!response.Ok && (response.Code is "runtime_busy" or "cancelled" || snapshot?.State is not ("vpn_ready" or "proxy_ready")))
        {
            notice.Text = "Подключение остановилось или изменилось во время проверки. Дождитесь готовности VPN или прокси и повторите проверку.";
            return;
        }
        if (response.Ok) notice.Text = !ConnectionDiagnostics.IsCurrent(snapshot, proxyCheck, DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            ? "Подключение изменилось; результат проверки больше не актуален. Запустите её ещё раз."
            : ConnectionDiagnostics.Successful(proxyCheck!.Results)
                ? "Проверка подключения пройдена. Результат действует две минуты."
                : "Проверка завершена. Причины и ограничения показаны в отчёте ниже.";
        if (response.Ok && proxyCheck != null && !ConnectionDiagnostics.Successful(proxyCheck.Results))
        {
            if (notification != null) notification.Severity = InfoBarSeverity.Warning;
            int slot = snapshot?.Slot is >= 0 and < 3 ? snapshot.Slot.Value : profiles.SelectedSlot;
            SetCorrection(ConnectionCorrections.Runtime("probe", snapshot, proxyCheck, profiles.Profiles[slot].Managed), slot);
        }
    }
    private Button? probeButton;
    private readonly TextBlock probeHint = Paragraph("");
    private FrameworkElement ProbeControls()
    {
        probeButton = Button("Проверить подключение", ProbeAsync, "Проверить DNS, маршруты и HTTPS действующего VPN либо HTTPS через локальный прокси. Сохранение настроек выбранного профиля для проверки не требуется.");
        var panel = new StackPanel { Spacing = 6 }; panel.Children.Add(probeHint); panel.Children.Add(probeButton); return panel;
    }
    // This action always follows the runtime, and can interrupt a pending start.
    private Button ConnectionButton()
    {
        var button = new Button { Content = "Подключить" };
        button.Click += async (_, _) => await ToggleConnectionAsync(header: true);
        return button;
    }
    private async Task ToggleConnectionAsync(bool header = false)
    {
        if (closing || exitPending) return;
        CancelAutomaticStartup();
        bool active = ConnectionPresentation.CanStopRuntime(snapshot);
        bool sameSlot = snapshot?.Slot == profiles.SelectedSlot;
        if (connectionRequestInFlight || active && (header || sameSlot)) await RunDisconnectAsync();
        else if (!active && profiles.Profiles[profiles.SelectedSlot].Managed && ManagedSetupLabel() != "Подключить")
            await RunAsync(() => managedNextAction?.Invoke() ?? Task.CompletedTask, "Подготовить готовый профиль");
        else await RunAsync(ConnectAsync, "Подключить");
    }
    private bool stoppingConnection;
    private async Task RunDisconnectAsync()
    {
        ClearStartupResume();
        CancelAutomaticStartup();
        if (stoppingConnection) return;
        int? operationSlot = snapshot?.Slot ?? profiles.SelectedSlot;
        bool checking = HashCheckPresentation.HasResults(snapshot) && ConnectionPresentation.CanStopRuntime(snapshot);
        stoppingConnection = true; RefreshUiState();
        if (serverMutations.Completion is { } completion)
        {
            notice.Text = "Завершаем операцию на сервере перед отключением…";
            await completion;
            if (closing || exitPending) { stoppingConnection = false; return; }
        }
        connectionCancellation?.Cancel();
        if (connectionRequestInFlight) managedCancellation?.Cancel();
        try { await DisconnectAsync(); if (!closing && !exitPending) notice.Text = checking ? "Проверка VK-хешей остановлена." : "Подключение остановлено."; }
        catch (Exception error)
        {
            string message = "Не удалось отключиться. Проверьте доступ к сервису.";
            RecordActionFailure(error, new(checking ? "Остановить проверку VK-хешей" : "Отключить подключение", "Подключение", operationSlot, "error"), "application_error", message);
            if (!closing)
            { if (notification != null) notification.Severity = InfoBarSeverity.Error; notice.Text = message; }
        }
        finally { stoppingConnection = false; if (!closing) RefreshUiState(); }
    }
    private void RefreshRuntimeDetails()
    {
        runtimeDetails.Text = DiagnosticReport.Build(snapshot, proxyCheck);
    }
    private Task CopyLogsAsync()
    {
        var package = new DataPackage(); package.SetText(JournalExport()); Clipboard.SetContent(package);
        ShowSuccess("Журнал скопирован. Его можно вставить в сообщение поддержке."); return Task.CompletedTask;
    }
    private async Task SaveReportAsync(bool logOnly, bool networkReport = false)
    {
        string text = logOnly ? JournalExport() : await CollectClientSupportReportAsync(networkReport);
        var picker = SavePicker("Reports", DiagnosticFileName(logOnly ? "Журнал" : networkReport ? "Диагностика-подключения" : "Диагностика-приложения"));
        picker.FileTypeChoices.Add("Текстовый отчёт", new List<string> { ".txt" });
        var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync());
        if (file == null) return;
        await LocalDocuments.WriteAsync(file.Path, text, overwrite: true);
        ShowSuccess(logOnly ? "Журнал сохранён в выбранный файл." : "Диагностический отчёт сохранён в выбранный файл.");
    }
}

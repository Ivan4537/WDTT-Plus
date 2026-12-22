using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.Windows.AppLifecycle;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;
using Tarvis.Admin;

namespace Tarvis.App;

internal sealed partial class MainWindow : Window
{
    private readonly PipeClient client = new();
    private readonly ConnectionCommands connectionCommands;
    private readonly UserVault vault = new();
    private readonly RemoteGateway remoteGateway = new();
    private readonly ManagedProfiles managed;
    private ProfileStore profiles;
    private readonly TextBlock status = new() { Text = "Сервис не проверен", MaxWidth = 280, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox slots = new() { Header = "Профиль", MinWidth = 240 };
    private readonly TextBox name = new() { Header = "Название" };
    private readonly TextBox host = new() { Header = "Адрес сервера" };
    private readonly SecretBox password = new() { Header = "Пароль подключения" };
    private readonly SecretBox hashes = new() { Header = "VK-хеши или ссылки звонков (до 4)", MaxLength = 4096 };
    private readonly NumberBox dtls = PortBox("DTLS-порт", 56000), wg = PortBox("Внутренний WG-порт", 56001), local = PortBox("Локальный транспорт", 9000), proxy = PortBox("Порт прокси", 1080);
    private readonly Slider workers = WorkerSlider(9);
    private readonly ComboBox mode = new() { Header = "Режим подключения", ItemsSource = new[] { "VPN · весь компьютер", "Прокси · HTTP и SOCKS5", "Прокси · SOCKS5", "Прокси · HTTP" }, SelectedIndex = 0 };
    private readonly CheckBox stream = new() { Content = "Только TURN TCP/TLS" };
    private readonly TextBox sni = new() { Header = "TLS SNI (необязательно)" };
    private readonly TextBox import = new() { Header = "Ссылка TARVIS или выданная HTTPS-ссылка", PlaceholderText = "wdtt://connect?... или https://wdttplus.ru/c/...", AcceptsReturn = true, MaxLength = ConnectionLink.MaxInputChars };
    private readonly StackPanel body = new() { Spacing = 12, Padding = new Thickness(20, 18, 20, 20), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ScrollViewer contentScroll = new();
    private readonly List<Button> actionButtons = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private TrayIcon? tray;
    private bool loading, polling, closing, busy, dirty, vaultAvailable = true;
    private ServiceSnapshot? snapshot;
    private ProxyCheck? proxyCheck;
    private int profileSelectionRequest;

    private StartupWindowVisibility? startupVisibility;
    public MainWindow(bool backgroundStartup = false)
    {
        connectionCommands = new(async (request, token) =>
        {
            var reply = await client.CallAsync(request, token);
            proxySharing.Remember(request, reply);
            return reply;
        });
        if (backgroundStartup) startupVisibility = new(WinRT.Interop.WindowNative.GetWindowHandle(this));
        Closed += (_, _) => AllowForegroundPresentation();
        managed = new(vault, remoteGateway);
        Title = "TARVIS · Windows";
        try { profiles = vault.Load(); }
        catch { profiles = new(); notice.Text = "Хранилище профилей недоступно. Сохранение отключено до восстановления."; vaultAvailable = false; }
        InitializeInterfaceMode();
        InitializeStartupPreferences(backgroundStartup);
        BuildShell();
        loading = true;
        slots.ItemsSource = profiles.Profiles.Select(ProfileChoice).ToArray(); slots.SelectedIndex = profiles.SelectedSlot;
        loading = false;
        slots.SelectionChanged += (_, _) => QueueProfileSelection();
        LoadProfile();
        foreach (var field in new[] { name, host, sni }) field.TextChanged += (_, _) => { ProfileFieldsChanged(); };
        hashes.PasswordChanged += (_, _) => { ProfileFieldsChanged(); };
        password.PasswordChanged += (_, _) => { ProfileFieldsChanged(); };
        foreach (var field in new[] { dtls, wg, local, proxy }) field.ValueChanged += (_, _) => { ProfileFieldsChanged(); };
        WireVkWorkerWarning();
        mode.SelectionChanged += (_, _) => { ProfileFieldsChanged(); };
        stream.Checked += (_, _) => { ProfileFieldsChanged(); };
        stream.Unchecked += (_, _) => { ProfileFieldsChanged(); };
        WireAdvancedFields();
        WireRouting();
        WireTrustedWifi();
        import.TextChanged += (_, _) => { if (!loading) { pendingDocument = null; pendingDocumentName = null; RefreshImportPresentation(); } };
        timer.Tick += async (_, _) => await PollAsync(); timer.Start();
        Closed += (_, _) => { closing = true; automaticStartupCancellation?.Cancel(); timer.Stop(); serverCancellation?.Cancel(); managedCancellation?.Cancel(); trustedResumeCancellation?.Cancel(); updateCancellation?.Cancel(); remoteGateway.Dispose(); tray?.Dispose(); };
        Activated += (_, e) =>
        {
            if (!closing) AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Tarvis.ico"));
            EnsureTray();
            if (!closing) RefreshUiState();
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            { WindowAttention.Clear(this); RequestProfileStatus(); _ = CheckApplicationUpdatesAutomaticallyAsync(true); }
        };
        AppWindow.Closing += (_, e) =>
        {
            // Hiding the owner must cancel its modal prompt as well, otherwise
            // restoring from the tray can leave the window permanently busy.
            activeDialog?.Hide();
            if (!closing && tray != null) { e.Cancel = true; AppWindow.Hide(); }
        };
        automaticStatusEnabled = true;
        profileStatusTimer.Tick += async (_, _) => await RefreshProfileStatusAutomaticallyAsync(interaction: false);
        profileStatusTimer.Start(); Closed += (_, _) => profileStatusTimer.Stop();
        InitializeApplicationUpdates();
        InitializeCatalogRefresh();
    }
    internal void AllowForegroundPresentation()
    {
        notifyTrayProblems = false;
        startupVisibility?.Dispose();
        startupVisibility = null;
    }
    private static NumberBox PortBox(string header, int value) => new() { Header = header, Value = value, Minimum = 1, Maximum = 65535 };
    private string currentOperation = "";
    private async Task RunAsync(Func<Task> action, string caption)
    {
        if (busy || exitPending || closing) return;
        currentOperation = caption;
        busy = true; slots.IsEnabled = false; SetBusyVisual(true); RefreshUiState();
        foreach (var button in actionButtons) button.IsEnabled = false;
        notice.Text = ""; if (notification != null) notification.Severity = InfoBarSeverity.Informational;
        bool failed = true;
        try { await ObserveActionAsync(action); failed = false; }
        catch (OperationCanceledException) when (closing || exitPending) { }
        catch (Exception) when (closing) { }
        catch (ProfileConflictException error) { ShowProfileConflict(error); }
        catch (ProfileEditException error) { ShowProfileFailure(error); }
        catch (LocalServiceAccessException error) { ShowServiceAccessFailure(error); }
        catch (AdminException error)
        {
            if (notification != null) notification.Severity = InfoBarSeverity.Error; notice.Text = error.Message;
            if (error.Code != "cancelled") SetCorrection(new(error.RequiresAccessReview ? "Проверить SSH-доступ" : "Открыть сервер",
                error.RequiresAccessReview ? "SSH-доступ" : "Мой сервер"), profiles.SelectedSlot);
        }
        catch (RemoteRequestException error) { if (notification != null) notification.Severity = InfoBarSeverity.Warning; ShowRemoteFailure(error); }
        catch (OperationCanceledException) { if (notification != null) notification.Severity = InfoBarSeverity.Warning; notice.Text = connectionRequestInFlight && connectionCancellation?.IsCancellationRequested != true ? "Служба не ответила вовремя. Проверьте её установку или повторите попытку." : "Запрос отменён."; }
        catch (FormatException) { if (notification != null) notification.Severity = InfoBarSeverity.Warning; notice.Text = "Файл, ссылка или пароль файла не подходят. Проверьте данные."; }
        catch (Exception error)
        {
            if (notification != null) notification.Severity = InfoBarSeverity.Error;
            notice.Text = LocalOperationFailure.Message(error);
            SetCorrection(new("Открыть журнал", "Журнал"), profiles.SelectedSlot);
        }
        finally
        {
            if (failed && !closing && notice.Text.Length > 0 && JournalOperation.KnownAction(caption))
            {
                var correction = notification?.ActionButton;
                notice.Text = "«" + caption + "»: " + notice.Text;
                if (notification != null) notification.ActionButton = correction;
            }
            busy = false;
            if (!closing)
            {
                slots.IsEnabled = true;
                foreach (var button in actionButtons) button.IsEnabled = true;
                currentOperation = ""; SetBusyVisual(exitPending); RefreshUiState();
            }
            if (!exitPending && !closing && activationQueue.Count > 0) DispatcherQueue.TryEnqueue(async () => await DrainActivationsAsync());
        }
    }
    private Button Button(string text, Func<Task> action, string? description = null, string? operation = null)
    {
        var button = new Button { Content = text, IsEnabled = !busy };
        Help(button, description ?? HelpText(text));
        actionButtons.Add(button);
        button.Click += async (_, _) => await RunAsync(action, operation ?? (string.IsNullOrEmpty(AutomationProperties.GetName(button)) ? text : AutomationProperties.GetName(button)));
        return button;
    }
    private void LoadProfile()
    {
        loading = true;
        vkPowerWarning.Reset(); vkWorkerPointerActive = vkWorkerKeyActive = false;
        var p = profiles.Profiles[profiles.SelectedSlot];
        // The editor keeps the original Unicode name; display-only flag rendering
        // must never remove it when an unrelated setting is saved.
        name.Text = string.IsNullOrEmpty(p.Name) ? p.DisplayName : p.Name; host.Text = p.Connection.Host; password.Password = p.Connection.Password; hashes.Password = p.Connection.Hashes;
        dtls.Value = p.Connection.DtlsPort; wg.Value = p.Connection.WgPort; local.Value = p.Connection.LocalPort; proxy.Value = p.ProxyPort;
        workers.Maximum = p.Connection.MaxWorkers > 0 ? p.Connection.MaxWorkers : 108;
        workers.Value = p.Workers; workers.IsEnabled = workers.Maximum > workers.Minimum;
        UpdateWorkerLabel(workers);
        mode.SelectedIndex = p.Mode switch { "vpn" => 0, "auto" => 1, "socks5" => 2, _ => 3 }; stream.IsChecked = p.StreamOnly; sni.Text = p.Sni;
        LoadAdvancedSettings(p);
        vkMode.SelectedIndex = p.VkTeams ? 0 : p.VkAuthorized ? 1 : 2;
        LoadRouting(p);
        LoadTrustedWifi(p);
        ClearServerView();
        LoadManagedView(p);
        savedEditorState = EditorState();
        loading = false; dirty = false; RefreshUiState(); RequestProfileStatus();
        if (pages.ContainsKey("Журнал")) RefreshLogs();
    }
    private ProfileStore Draft()
    {
        if (!vaultAvailable) throw new ProfileEditException("Хранилище недоступно. Сначала перезагрузите сохранённые профили.");
        int Number(NumberBox field) => double.IsFinite(field.Value) && field.Value == Math.Truncate(field.Value)
            ? checked((int)field.Value) : throw new ProfileEditException("Порты должны быть целыми числами.", "profile_ports");
        var p = ProfileEdits.Clone(profiles).Profiles[profiles.SelectedSlot];
        if (!p.Managed)
        {
            p.Name = name.Text == $"VPN {p.Slot + 1}" ? "" : name.Text;
            p.Connection = new() { Host = host.Text.Trim(), Password = password.Password, Hashes = hashes.Password,
                DtlsPort = Number(dtls), WgPort = Number(wg), LocalPort = Number(local), MaxWorkers = p.Connection.MaxWorkers };
        }
        p.Workers = checked((int)workers.Value); p.Mode = mode.SelectedIndex switch { 0 => "vpn", 1 => "auto", 2 => "socks5", _ => "http" }; p.ProxyPort = Number(proxy); p.StreamOnly = stream.IsChecked == true; p.Sni = sni.Text.Trim();
        p.Options = ReadAdvancedSettings();
        p.TrustedNetworks = ReadTrustedWifi();
        try { p.Routing = ReadRouting(); }
        catch (ArgumentException error) when (error.ParamName == "dns") { throw new ProfileEditException("Проверьте собственные DNS: допустимы до четырёх IPv4-адресов через запятую.", "profile_dns"); }
        catch (ArgumentException) { throw new ProfileEditException("Некорректное правило маршрутизации. Укажите IPv4, CIDR, диапазон или точный домен.", "profile_rules"); }
        return p.Managed ? ProfileEdits.ReplaceManagedLocal(profiles, p) : ProfileEdits.Replace(profiles, p);
    }
    private void Commit(ProfileStore candidate)
    {
        if (!vaultAvailable) throw new ProfileEditException("Хранилище недоступно. Сначала перезагрузите сохранённые профили.");
        vault.Save(candidate);
        profiles = candidate;
        RefreshProfiles();
    }
    private void RefreshProfiles()
    {
        bool previous = loading; loading = true;
        try
        {
            // Keep ComboBox containers alive. Replacing ItemsSource while WinUI
            // is committing a selection can invalidate its selected presenter.
            foreach (var profile in profiles.Profiles)
                if (profileChoices.TryGetValue(profile.Slot, out var choice)) choice.Update(profile);
            if (slots.SelectedIndex != profiles.SelectedSlot) slots.SelectedIndex = profiles.SelectedSlot;
        }
        finally { loading = previous; }
        LoadProfile();
    }
    private void QueueProfileSelection()
    {
        if (loading || slots.SelectedIndex < 0 || slots.SelectedIndex == profiles.SelectedSlot) return;
        CancelAutomaticStartup();
        int selected = slots.SelectedIndex, request = ++profileSelectionRequest;
        // SelectionChanged runs inside ComboBox's own selection transaction.
        // Do not reset its selection, disable it or replace its children there.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            if (closing || request != profileSelectionRequest) return;
            try
            {
                if (selected != profiles.SelectedSlot) await RunAsync(() => SelectSlotAsync(selected, reconnectIfActive: true), "Переключить профиль");
            }
            finally
            {
                bool previous = loading; loading = true;
                try { if (!closing && slots.SelectedIndex != profiles.SelectedSlot) slots.SelectedIndex = profiles.SelectedSlot; }
                finally { loading = previous; }
            }
        });
    }
    private void SaveProfile()
    {
        CancelAutomaticStartup();
        Commit(Draft()); ShowSuccess("Профиль сохранён");
        RecordJournalSuccess("Параметры профиля сохранены.");
    }
    private async Task SelectSlotAsync(int slot, bool reconnectIfActive = false)
    {
        CancelAutomaticStartup();
        if (slot is < 0 or > 2 || slot == profiles.SelectedSlot) return;
        // Save a valid draft instead of discarding it or asking on every switch.
        // An invalid draft stays in the editor, with the usual field guidance.
        var candidate = dirty ? Draft() : ProfileEdits.Clone(profiles);
        ServiceSnapshot? previous = snapshot;
        if (uiServiceAvailable || ProfileSwitch.HasConnection(previous))
        {
            var reply = await client.CallAsync(new());
            if (closing || exitPending) throw new OperationCanceledException();
            if (!reply.Ok || reply.Snapshot is not { InstanceId: var id } || id == Guid.Empty)
                throw new ProfileEditException("Не удалось проверить текущее подключение. Переключение не выполнено. Повторите попытку.", "service_unavailable");
            Update(reply); previous = snapshot;
        }
        // Editor/recovery navigation also selects a slot, but must not start VPN.
        bool reconnect = reconnectIfActive && ProfileSwitch.ShouldReconnect(previous, slot);
        candidate.SelectedSlot = slot;
        Commit(candidate);
        if (!reconnect) return;
        string problem = ProfileSwitch.TargetProblem(profiles.Profiles[slot]);
        if (problem.Length > 0)
        {
            connectionNotices.Release();
            ShowConnectionNotice(new($"Профиль «{profiles.Profiles[slot].DisplayName}» выбран для настройки. Подключение «{profiles.Profiles[previous!.Slot!.Value].DisplayName}» продолжает работу. {problem}", "warning"));
            SetCorrection(new("Настроить профиль", profiles.Profiles[slot].Managed ? "Доступ и хеши" : "Параметры профиля"), slot);
            return;
        }
        await ConnectAsync(new(previous!.InstanceId, previous.Generation));
    }
    private async Task ReloadProfilesAsync()
    {
        if (dirty && !await ConfirmAsync("Загрузить сохранённые настройки?", "Несохранённые изменения в форме будут заменены настройками с этого компьютера. Работающее подключение продолжит работу.", "Загрузить настройки")) return;
        var current = vault.Load(); profiles = current; vaultAvailable = true;
        RefreshProfiles(); ShowSuccess("Сохранённые настройки подключений загружены.");
    }
    private void ShowProfileConflict(ProfileConflictException error)
    {
        notice.Text = error.Message;
        if (notification == null) return;
        notification.Severity = InfoBarSeverity.Warning;
        notification.ActionButton = Button("Загрузить сохранённые настройки", ReloadProfilesAsync);
    }
    private Task ConnectAsync() => ConnectAsync(null);
    private async Task ConnectAsync(RuntimeExpectation? expected)
    {
        var candidate = Draft();
        string missing = ConnectionPresentation.Missing(candidate.Profiles[candidate.SelectedSlot], requireHashes: !candidate.Profiles[candidate.SelectedSlot].Managed);
        if (missing.Length > 0) throw new ProfileEditException(missing, string.IsNullOrWhiteSpace(candidate.Profiles[candidate.SelectedSlot].Connection.Host) ? "profile_host" : string.IsNullOrEmpty(candidate.Profiles[candidate.SelectedSlot].Connection.Password) ? "profile_password" : "profile_hashes");
        StopSpeedTest("Подготавливается новое подключение. Замер отменён; после подключения запустите его заново.");
        using var cancellation = new CancellationTokenSource(); connectionCancellation = cancellation;
        connectionRequestInFlight = true; RefreshUiState();
        try
        {
        if (expected == null)
        {
            var current = await client.CallAsync(new(), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!current.Ok || current.Snapshot is not { InstanceId: var id } value || id == Guid.Empty)
                throw new ProfileEditException("Не удалось проверить службу подключения. Повторите попытку.", "service_unavailable");
            Update(current); expected = new(value.InstanceId, value.Generation);
        }
        Commit(candidate);
        ShowConnectionNotice(connectionNotices.Begin(candidate.Profiles[candidate.SelectedSlot].Managed ? "Проверяем доступ профиля…" : "Запускаем подключение…", snapshot));
        var start = await ManagedCallAsync(token => managed.PrepareStartAsync(candidate.SelectedSlot, token));
        cancellation.Token.ThrowIfCancellationRequested();
        profiles = vault.Load(); RefreshProfiles();
        var result = await connectionCommands.SendAsync(new() { Operation = "connect_if_current", Start = start, ExpectedRuntime = expected }, cancellation.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        if (!result.Ok && result.Code == "remote_management_active" && start.Mode == "vpn")
        {
            if (!await ConfirmAsync("Удалённый доступ может прерваться", "Обнаружено активное подключение RDP или WinRM. VPN блокирует доступ через физическую сеть, поэтому текущий сеанс может оборваться. Продолжайте только при наличии другого способа управления компьютером.", "Подключить VPN"))
            { notice.Text = "Подключение отменено."; return; }
            start = await ManagedCallAsync(token => managed.PrepareStartAsync(candidate.SelectedSlot, token));
            profiles = vault.Load(); RefreshProfiles();
            start.ConfirmRemoteDisconnect = true;
            result = await connectionCommands.SendAsync(new() { Operation = "connect_if_current", Start = start, ExpectedRuntime = expected }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        if (!result.Ok && VpnSharingPolicy.KnownCode(result.Code))
            journalHistory.AddAction(candidate.SelectedSlot, "warning", "Подключение: " + VpnSharingPolicy.Message(result.Code), result.Code);
        Update(result, connectionReply: true);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new ProfileEditException("Служба подключения не ответила вовремя. Повторите попытку; если ошибка сохраняется, восстановите приложение установщиком.", "service_unavailable"); }
        catch (LocalServiceAccessException) { throw; }
        catch (IOException) { throw new ProfileEditException("Не удалось связаться со службой подключения. Проверьте её установку или восстановите приложение.", "service_unavailable"); }
        finally { connectionCancellation = null; connectionRequestInFlight = false; if (!closing) RefreshUiState(); }
    }
    private async Task DisconnectAsync()
    {
        hotspotPreparationSlot = -1;
        StopSpeedTest("Замер отменён при отключении подключения.");
        trustedResumeCancellation?.Cancel();
        var reply = await connectionCommands.SendAsync(new() { Operation = "disconnect" });
        if (!closing && !exitPending) Update(reply);
    }
    private async Task PollAsync()
    {
        if (closing || exitPending || polling) return; polling = true;
        try
        {
            if (automaticStartupQueued && tray == null) EnsureTray();
            var reply = await client.CallAsync(new());
            if (closing || exitPending) return;
            Update(reply); TryDeliverStartupNotification();
            if (reply.Snapshot is { } vkSnapshot) StartVkTurnWork(vkSnapshot);
            await mobileHotspot.ObserveOwnedAsync();
            await RefreshHotspotStateAsync();
            await MaintainHotspotPowerAsync();
            if (!busy && !closing && !exitPending && reply.Ok && mobileHotspot.StopRequested && HotspotCanStopWithoutInterruptingConnection())
                await RunAsync(StopOwnedHotspotNowAsync, "Остановить хот-спот");
            await RestoreTrustedIfNeededAsync();
            if (!closing) await TryAutomaticCaptchaAsync();
        }
        catch (Exception error)
        {
            if (!closing)
            {
                serviceAccessCode = error is LocalServiceAccessException access ? access.Code : "";
                status.Text = LocalServiceAccess.Title(serviceAccessCode); RefreshUiState(serviceUnavailable: true);
                if (notifyTrayProblems && !WindowAttention.IsDisplayed(this))
                {
                    notice.Text = LocalServiceAccess.Message(serviceAccessCode);
                    if (notification != null) notification.Severity = InfoBarSeverity.Error;
                    NotifyTrayProblem();
                }
            }
        }
        finally { polling = false; }
    }
    private void Update(RpcResponse response, bool connectionReply = false)
    {
        serviceAccessCode = "";
        if (response.Snapshot is not { } value) { status.Text = StatusText.Error(response.Code); notice.Text = status.Text; if (notification != null) notification.Severity = InfoBarSeverity.Error; RefreshUiState(serviceUnavailable: true); return; }

        if (snapshot is { } current && current.InstanceId == value.InstanceId && (value.Generation < current.Generation ||
            value.Generation == current.Generation && (value.Logs.LastOrDefault()?.Sequence ?? 0) < (current.Logs.LastOrDefault()?.Sequence ?? 0)))
        {
            // A newer poll may have reached readiness before the connect RPC.
            // Finish its notice using the accepted state, never the stale reply.
            if (connectionReply) RefreshConnectionNotice(current, true, "ok", connectionReply: true);
            return;
        }
        if (snapshot?.InstanceId != value.InstanceId) proxyCheck = null;
        value = RuntimeTelemetryTracker.PreserveLatestSnapshot(snapshot, value, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        value = SessionTraffic.PreserveLatest(snapshot, value);
        snapshot = value;
        ObserveStartupConnection(value);
        if (response.Check != null) proxyCheck = response.Check;
        if (!ConnectionDiagnostics.IsForConnection(value, proxyCheck, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) proxyCheck = null;
        status.Text = StatusText.State(value.State);
        RefreshConnectionNotice(value, response.Ok, response.Code, connectionReply);
        RefreshRuntimeDetails(); RefreshLogs(); RefreshUiState(serviceUnavailable: false);
    }
    private Task CopyDiagnosticsAsync() => CopyDiagnosticsAsync(false);
    private async Task CopyDiagnosticsAsync(bool networkReport)
    {
        string report = await CollectClientSupportReportAsync(networkReport);
        var package = new DataPackage(); package.SetText(report); Clipboard.SetContent(package);
        ShowSuccess(networkReport ? "Отчёт подключения с журналом скопирован." : "Отчёт приложения и устройства скопирован.");
    }
}

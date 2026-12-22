using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly AdminClient admin = new(new SshAdminTransport());
    private readonly TextBlock serverStatus = Paragraph("Сохраните SSH-доступ и обновите список клиентов.");
    private readonly ListView serverClients = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 420 };
    private readonly TextBox serverSearch = new() { PlaceholderText = "Поиск по названию или состоянию клиента", Header = "Поиск клиентов" };
    private int[] visibleClientIndices = [];
    private string filteredServerQuery = "";
    private ContentControl? selectedClientActions;
    private AdminReply? serverReply;
    private CancellationTokenSource? serverCancellation;
    private readonly ServerMutationGate serverMutations = new();

    private void ShowServerSection()
    {
        ConfigureClientList();
        selectedClientActions = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = TwoColumns(Button("Сведения о клиенте", () => ClientActionAsync("details")),
                new DropDownButton { Content = "Действия с клиентом", Flyout = ClientActionsMenu(false) }) };
        AddCard("Клиенты", "Выберите клиента для просмотра или изменения. Параметры и ограничения сохраняются на вашем сервере.",
            TwoColumns(Primary("Обновить список", RefreshServerAsync), More("Добавить клиента", ("Создать клиента", CreateServerClientAsync), ("Импортировать из .wdtt", ImportServerClientAsync))),
            serverStatus, selectedClientActions, FormColumns(serverSearch, serverClientFilter), serverClientCount, serverEmpty, ClientTableView());

        serverSearch.TextChanged += (_, _) => FilterServerClients();
        serverClients.RightTapped += (_, e) => SelectContextRow(serverClients, e.OriginalSource);
        // Right-click and keyboard context-menu access use the same confirmed operations.
        serverClients.ContextFlyout = ClientActionsMenu(true);
    }
    private void ClearServerView()
    {
        serverReply = null; serverClientCount.Text = ""; visibleClientIndices = []; serverClients.ItemsSource = null; serverSearch.Text = "";
        ClearBackupView();
        serverStatus.Text = profiles.Profiles[profiles.SelectedSlot].Server is { } access
            ? $"SSH: {access.Host}:{access.Port}. Обновите список клиентов."
            : "SSH-доступ для этого профиля не сохранён.";
    }
    private ServerAccess ServerTarget()
    {
        if (!vaultAvailable || profiles.Profiles[profiles.SelectedSlot].Managed) throw new ProfileEditException("Администрирование доступно для обычного профиля с сохранённым SSH-доступом.");
        var target = profiles.Profiles[profiles.SelectedSlot].Server ?? throw new ProfileEditException("Сначала настройте SSH-доступ к вашему Linux-серверу.", "server_access");
        target.Validate(); return target;
    }
    private async Task<AdminReply> ServerCallAsync(ServerAccess target, AdminOperation operation)
    {
        using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
        int slot = profiles.SelectedSlot, attempt = 0;
        var journalOperation = new JournalOperation(currentOperation, currentSection, slot, "warning");
        var before = snapshot;
        var request = new AdminClient(new SshAdminTransport(result => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing) return;
            attempt++;
            var after = snapshot;
            string path = after?.State == "vpn_ready" ? RuntimePathSample.Describe(after.TransportPath) : "VPN TARVIS не готов";
            bool changed = before?.Generation != after?.Generation || before?.TransportEpoch != after?.TransportEpoch;
            journalHistory.AddAction(slot, result.Code == "reply_received" ? "info" : "warning",
                journalOperation.Describe(result.Summary) + $" · попытка {attempt}. Канал TARVIS: {path}." +
                (changed ? " Состояние подключения TARVIS менялось во время запроса." : "") +
                " Маршрут SSH выбирает Windows.", "ssh_request");
            if (currentSection == "Журнал") RefreshLogs();
        })));
        try { return operation.Mutating
            ? await serverMutations.RunAsync(() => request.RunAsync(target, operation, cancel.Token))
            : await request.RunAsync(target, operation, cancel.Token); }
        catch (AdminException error) when (error.Code == "uncertain") { ClearServerView(); throw; }
        finally { serverCancellation = null; }
    }
    private async Task ConfigureServerAsync()
    {
        if (!vaultAvailable || profiles.Profiles[profiles.SelectedSlot].Managed) throw new ProfileEditException("Настройка SSH доступна только для обычного профиля с доступным хранилищем.");
        if (dirty && !await ConfirmAsync("Продолжить настройку сервера?", "Несохранённые изменения настроек подключения будут потеряны.", "Продолжить")) return;
        int configuredSlot = profiles.SelectedSlot;
        long configuredRevision = profiles.StorageRevision;
        var saved = profiles.Profiles[configuredSlot].Server;
        var address = new TextBox { Header = "SSH-адрес · обязательно", PlaceholderText = "Домен или IPv4 сервера", Text = saved?.Host ?? profiles.Profiles[profiles.SelectedSlot].Connection.Host };
        var port = PortBox("SSH-порт", saved?.Port ?? 22);
        var user = new TextBox { Header = "SSH-пользователь · обязательно", Text = saved?.User ?? "root" };
        var pass = new SecretBox { Header = "SSH-пароль · обязательно", Password = saved?.Password ?? "" };
        var key = new SecretBox { Multiline = true, Header = "Закрытый SSH-ключ · обязательно", MaxLength = 32768, Password = saved?.PrivateKey ?? "" };
        var phrase = new SecretBox { Header = "Парольная фраза ключа · если ключ зашифрован", Password = saved?.Passphrase ?? "" };
        var main = new SecretBox { Header = "Главный пароль сервера", Password = saved?.MainPassword ?? "" };
        var sudo = new CheckBox { Content = "Запуск через sudo без запроса пароля (sudo -n)", IsChecked = saved?.Sudo ?? false };
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(FormSection("1. Адрес сервера", "Обязательные данные SSH от провайдера. Порт обычно 22.", address, FormColumns(user, port)));
        var auth = new ComboBox { Header = "Способ входа SSH", ItemsSource = new[] { "По паролю", "По SSH-ключу" }, SelectedIndex = string.IsNullOrEmpty(saved?.PrivateKey) ? 0 : 1 };
        var keyFile = new Button { Content = "Загрузить закрытый ключ из файла" };
        var keyNotice = Paragraph("");
        var keyFields = new StackPanel { Spacing = 10 }; foreach (var field in new UIElement[] { keyFile, keyNotice, key, phrase }) keyFields.Children.Add(field);
        void SelectAuthentication() { bool byKey = auth.SelectedIndex == 1; pass.Visibility = byKey ? Visibility.Collapsed : Visibility.Visible; keyFields.Visibility = byKey ? Visibility.Visible : Visibility.Collapsed; }
        auth.SelectionChanged += (_, _) => SelectAuthentication(); SelectAuthentication();
        panel.Children.Add(FormSection("2. Вход в Linux", "Выберите один способ. Для ключа используйте файл или вставьте его текст.", auth, pass, keyFields));
        panel.Children.Add(FormSection("3. Управление TARVIS", "Главный пароль TARVIS обязателен и отличается от пароля SSH. Для существующего TARVIS укажите текущий; для новой установки задайте новый.", main,
            Details("Дополнительно: права Linux", Paragraph("Для root менять ничего не нужно. Для другого пользователя заранее настройте sudo без запроса пароля."), sudo)));
        panel.Children.Add(FormSection("Проверка подлинности сервера", "После нажатия «Сохранить» приложение получит ключ сервера. При первом подключении попросим подтвердить доверие; затем проверим вход по SSH. Команды на сервере при этом не запускаются."));
        if (saved != null) panel.Children.Add(Details("Сохранённый ключ сервера", Paragraph($"{saved.Host}:{saved.Port}"), new TextBox { Text = saved.HostKey, IsReadOnly = true }));
        var validation = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error }; panel.Children.Insert(0, validation);
        var formScroll = new ScrollViewer { Content = panel, MaxHeight = 540 };
        var dialog = Dialog("SSH-доступ к серверу", formScroll, "Сохранить");
        dialog.Opened += (_, _) => { if (validation.IsOpen) formScroll.ChangeView(null, 0, null, true); };
        ServerAccess ReadAccess()
        {
            if (!ConnectionLink.ValidHost(address.Text.Trim())) throw new ProfileEditException("В блоке 1 укажите домен или IPv4 SSH-сервера без протокола и порта.");
            if (string.IsNullOrWhiteSpace(user.Text)) throw new ProfileEditException("В блоке 1 укажите учётную запись Linux для SSH.");
            if (auth.SelectedIndex == 0 && pass.Password.Length == 0) throw new ProfileEditException("В блоке 2 введите пароль SSH или выберите вход по ключу.");
            if (auth.SelectedIndex == 1 && key.Password.Length == 0) throw new ProfileEditException("В блоке 2 загрузите файл закрытого ключа или вставьте его полный текст.");
            if (main.Password.Length == 0) throw new ProfileEditException("В блоке 3 укажите отдельный главный пароль сервера.");
            if (!double.IsFinite(port.Value) || port.Value != Math.Truncate(port.Value)) throw new ProfileEditException("SSH-порт должен быть целым числом от 1 до 65535.");
            var value = new ServerAccess { Host = address.Text.Trim(), Port = checked((int)port.Value), User = user.Text.Trim(),
                Password = auth.SelectedIndex == 0 ? pass.Password : "", PrivateKey = auth.SelectedIndex == 1 ? key.Password : "", Passphrase = auth.SelectedIndex == 1 ? phrase.Password : "",
                MainPassword = main.Password, Sudo = sudo.IsChecked == true };
            value.ValidateCredentials(); return value;
        }
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try { ReadAccess(); validation.IsOpen = false; validation.Title = ""; }
            catch (Exception error) when (error is ProfileEditException or OverflowException)
            { args.Cancel = true; validation.Message = error is ProfileEditException ? error.Message : "SSH-порт должен быть от 1 до 65535."; validation.IsOpen = true; dialog.DispatcherQueue.TryEnqueue(() => formScroll.ChangeView(null, 0, null, true)); }
        };
        keyFile.Click += async (_, _) =>
        {
            keyFile.IsEnabled = false; dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var picker = OpenPicker("SshKeys"); picker.FileTypeFilter.Add("*");
                var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync());
                if (file != null)
                {
                    if (new FileInfo(file.Path).Length > 32768) throw new InvalidDataException();
                    string contents = await LocalDocuments.ReadAsync(file.Path);
                    if (contents.Length > 32768 || !contents.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) throw new InvalidDataException();
                    key.Password = contents; auth.SelectedIndex = 1; pass.Password = ""; keyNotice.Text = "Ключ загружен; пароль SSH очищен.";
                }
            }
            catch { keyNotice.Text = "Не удалось прочитать ключ. Проверьте формат и размер файла (до 32 КиБ)."; }
            finally { keyFile.IsEnabled = true; dialog.IsPrimaryButtonEnabled = true; }
        };
        try
        {
            while (true)
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                var access = ReadAccess();
                using var cancellation = new CancellationTokenSource(); serverCancellation = cancellation;
                var checking = new StackPanel { Spacing = 12 };
                checking.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32 });
                checking.Children.Add(Paragraph($"Получаем ключ SSH-сервера {access.Host}:{access.Port}. Пароль и команды на сервер не отправляются."));
                var progress = Dialog("Проверяем SSH-сервер", checking); progress.CloseButtonText = "Отмена";
                progress.Closing += (_, _) => cancellation.Cancel();
                var progressShown = progress.ShowAsync();
                string actual;
                try { actual = await SshHostKeyProbe.ReadAsync(access.Host, access.Port, cancellation.Token); }
                catch (AdminException error)
                {
                    if (error.Code == "cancelled") return;
                    validation.Title = "Не удалось получить ключ SSH-сервера";
                    validation.Message = error.Message; validation.Severity = InfoBarSeverity.Error; validation.IsOpen = true;
                    continue;
                }
                finally { serverCancellation = null; progress.Hide(); await progressShown; }
                bool sameServer = saved != null && string.Equals(saved.Host, access.Host, StringComparison.OrdinalIgnoreCase) && saved.Port == access.Port;
                bool changed = sameServer && saved!.HostKey != actual;
                if (sameServer && !changed) { access.BotAdminId = saved!.BotAdminId; access.BotToken = saved.BotToken; }
                if (!sameServer || changed)
                {
                    var trust = new StackPanel { Spacing = 12 };
                    trust.Children.Add(Paragraph($"Сервер: {access.Host}:{access.Port}"));
                    trust.Children.Add(Paragraph(changed
                        ? "Ключ сервера изменился. Это возможно после переустановки, но также может означать подмену сервера. Не продолжайте, пока не проверите новый ключ через доверенную консоль провайдера."
                        : "Это первое подключение к этому SSH-серверу. Сверьте отпечаток с ключом в доверенной консоли провайдера. После подтверждения приложение запомнит его и будет проверять перед отправкой пароля."));
                    if (changed) trust.Children.Add(new TextBox { Header = "Прежний ключ", Text = saved!.HostKey, IsReadOnly = true });
                    trust.Children.Add(new TextBox { Header = "Ключ сервера · SHA256", Text = actual, IsReadOnly = true });
                    var confirmation = Dialog(changed ? "Подтвердить новый ключ сервера?" : "Доверять этому SSH-серверу?", trust, "Доверять и сохранить");
                    if (changed)
                    {
                        var verified = new CheckBox { Content = "Новый ключ проверен через доверенную консоль сервера" };
                        confirmation.IsPrimaryButtonEnabled = false;
                        verified.Checked += (_, _) => confirmation.IsPrimaryButtonEnabled = true;
                        verified.Unchecked += (_, _) => confirmation.IsPrimaryButtonEnabled = false;
                        trust.Children.Add(verified);
                    }
                    if (await confirmation.ShowAsync() != ContentDialogResult.Primary) continue;
                }
                access.HostKey = actual; access.Validate();
                using var loginCancellation = new CancellationTokenSource(); serverCancellation = loginCancellation;
                var loginPanel = new StackPanel { Spacing = 12 };
                loginPanel.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32 });
                loginPanel.Children.Add(Paragraph("Проверяем вход по SSH с подтверждённым ключом сервера. Команды TARVIS и изменения настроек не выполняются."));
                var loginProgress = Dialog("Проверяем вход в Linux", loginPanel); loginProgress.CloseButtonText = "Отмена";
                loginProgress.Closing += (_, _) => loginCancellation.Cancel();
                var loginShown = loginProgress.ShowAsync();
                try
                {
                    // Opening and disposing this pinned SSH session performs authentication only.
                    await using var session = await new SshDeployTransport().OpenAsync(access, loginCancellation.Token);
                }
                catch (AdminException error)
                {
                    if (error.Code == "cancelled") return;
                    validation.Title = "Не удалось войти по SSH";
                    validation.Message = error.Message; validation.Severity = InfoBarSeverity.Error; validation.IsOpen = true;
                    continue;
                }
                finally { serverCancellation = null; loginProgress.Hide(); await loginShown; }
                if (profiles.SelectedSlot != configuredSlot || profiles.StorageRevision != configuredRevision)
                    throw new ProfileEditException("Профиль изменился во время настройки SSH. Откройте настройку доступа заново.", "server_access");
                var candidate = ProfileEdits.Clone(profiles); candidate.Profiles[candidate.SelectedSlot].Server = access;
                if (!ConnectionPresentation.HasConnection(candidate.Profiles[candidate.SelectedSlot])) candidate.Profiles[candidate.SelectedSlot].Mode = "vpn";
                Commit(candidate);
                RecordJournalSuccess("SSH-доступ сохранён: ключ сервера и вход в Linux проверены. Главный пароль TARVIS ещё не проверен.");
                ShowSuccess("SSH-доступ сохранён: вход в Linux проверен. Главный пароль TARVIS ещё не проверен.");
                return;
            }
        }
        finally { pass.Password = key.Password = phrase.Password = main.Password = ""; }
    }
    private async Task ForgetServerAsync()
    {
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения профиля.");
        if (!await ConfirmAsync("Удалить локальный SSH-доступ?", "Пароли и ключ этого сервера будут удалены из выбранного профиля. Настройки на сервере не меняются.", "Удалить доступ")) return;
        var candidate = ProfileEdits.Clone(profiles); candidate.Profiles[candidate.SelectedSlot].Server = null; Commit(candidate);
        ShowSuccess("Локальный SSH-доступ удалён.");
    }
    private async Task RefreshServerAsync()
    {
        var target = ServerTarget(); ClearServerView();
        var result = await ServerCallAsync(target, AdminOperation.List()); serverReply = result;
        serverStatus.Text = $"SSH: {target.Host}:{target.Port}\n" + result.Summary(target);
        FilterServerClients(); ShowSuccess("Данные сервера и список клиентов обновлены.");
        RecordJournalSuccess("Данные сервера и список клиентов получены.");
    }
    private void FilterServerClients()
    {
        string? selectedPassword = serverReply != null && serverClients.SelectedIndex >= 0 && serverClients.SelectedIndex < visibleClientIndices.Length
            ? serverReply.Clients[visibleClientIndices[serverClients.SelectedIndex]].Password : null;
        serverClients.SelectedIndex = -1;
        if (serverReply == null) { visibleClientIndices = []; serverClients.ItemsSource = null; serverClientCount.Text = ""; return; }
        var target = ServerTarget();
        var clean = new Redactor(new[] { target.Password, target.MainPassword, target.PrivateKey, target.Passphrase }
            .Concat(serverReply.Clients.SelectMany(c => new[] { c.Password }.Concat(c.Hashes.Split(',')))));
        string query = serverSearch.Text.Trim(); filteredServerQuery = query;
        bool Match(AdminClientInfo c) => (query.Length == 0 || (clean.Clean(c.Title) + " " + c.StatusLabel).Contains(query, StringComparison.OrdinalIgnoreCase)) &&
            (serverClientFilter.SelectedIndex switch { 1 => c.Status == "active", 2 => c.Status == "deactivated", 3 => c.Status is "expired" or "expired_retained", 4 => !c.Bound, _ => true });
        visibleClientIndices = Enumerable.Range(0, serverReply.Clients.Count).Where(i => Match(serverReply.Clients[i])).ToArray();
        serverClients.ItemsSource = visibleClientIndices.Select(i => { var c = serverReply.Clients[i]; return new ServerClientRow(c) {
            Title = clean.Clean(c.Title), Status = c.StatusLabel, Access = c.ExpiryLabel,
            Device = c.Bound ? "Устройство привязано" : "Без устройства",
            Download = "↓ " + DataSize.Format(c.DownBytes), Upload = "↑ " + DataSize.Format(c.UpBytes), Ports = c.Ports.Replace(",", " / "),
            Limits = ClientLimitsSummary(c.Limits)
        }; }).ToArray();
        serverClientCount.Text = $"Показано: {visibleClientIndices.Length} из {serverReply.Clients.Count}";
        serverClients.SelectedIndex = Array.FindIndex(visibleClientIndices, i => serverReply.Clients[i].Password == selectedPassword);
        RefreshUiState();
    }
    private AdminClientInfo SelectedServerClient() => serverReply != null && filteredServerQuery == serverSearch.Text.Trim() && serverClients.SelectedIndex >= 0 && serverClients.SelectedIndex < visibleClientIndices.Length
        ? serverReply.Clients[visibleClientIndices[serverClients.SelectedIndex]] : throw new ProfileEditException("Обновите список и выберите клиента.");
    private async Task AfterServerMutationAsync(AdminReply result, ServerAccess target)
    {
        string summary = "Сервер подтвердил выполнение операции.";
        if (result.RestartRequired) summary += " Сервер сообщает о необходимости перезапуска; автоматически он не выполняется.";
        try { await RefreshServerAsync(); ShowSuccess(summary); }
        catch (AdminException) { ClearServerView(); if (notification != null) notification.Severity = InfoBarSeverity.Warning; notice.Text = summary + " Обновить список не удалось; повторите обновление вручную."; }
    }
    private Task CreateServerClientAsync() => CreateDetailedClientAsync();
    private async Task ClientActionAsync(string operation)
    {
        var target = ServerTarget(); var selected = SelectedServerClient();
        if (operation == "details")
        {
            var result = await ServerCallAsync(target, AdminOperation.Client(operation, selected.Password));
            await ShowClientInformationAsync(result, target); return;
        }
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(ClientOverview(selected, ClientRedactor(selected, target)));
        var server = Paragraph($"Сервер · {target.Host}:{target.Port}"); server.Opacity = .7; panel.Children.Add(server);
        string title = operation switch { "delete" => "Удалить клиента?", "unbind" => "Отвязать устройство клиента?",
            "activate" => "Активировать клиента?", "deactivate" => "Отключить клиента?", "set-label" => "Изменить название?",
            "set-expiry" => "Изменить срок от текущего момента?", "set-ports" => "Изменить порты?", "set-hash" => "Заменить VK-хеши?", _ => "Заменить пароль клиента?" };
        string explanation = operation switch
        {
            "delete" => "Клиент потеряет доступ к серверу. Его запись, статистика и история будут удалены.",
            "unbind" => "Текущее устройство будет отключено. При следующем подключении клиент сможет привязать устройство заново.",
            "activate" => "Доступ клиента будет включён. Срок доступа и ограничения сохранятся.",
            "deactivate" => "Устройство потеряет доступ. Запись клиента, статистика и история сохранятся.",
            "set-expiry" => "Новый срок отсчитывается от момента сохранения. 0 дней — бессрочный доступ.",
            "set-ports" => "Порядок портов: DTLS, WireGuard, локальный. Укажите три числа через запятую.",
            "set-hash" => "Новый набор заменит все VK-хеши клиента. Пустое поле удалит сохранённый набор.",
            "set-password" => "После изменения передайте клиенту новую ссылку подключения.", _ => ""
        };
        if (explanation.Length > 0) panel.Children.Add(Paragraph(explanation));
        TextBox? text = null; SecretBox? secret = null;
        if (operation is "set-label" or "set-expiry" or "set-ports")
        {
            text = new TextBox { Header = operation == "set-expiry" ? "Срок · дней (0–365)" : operation == "set-ports" ? "Порты · DTLS, WireGuard, локальный" : "Название",
                Text = operation == "set-label" ? selected.Label : operation == "set-ports" ? selected.Ports : "30" }; panel.Children.Add(text);
        }
        if (operation is "set-hash" or "set-password") { secret = new SecretBox { Header = operation == "set-hash" ? "Новые хеши (пусто — удалить)" : "Новый пароль клиента (16 символов совместимого алфавита)"  , Multiline = operation == "set-hash", Password = operation == "set-hash" ? selected.Hashes : "" }; panel.Children.Add(secret); }
        if (operation == "set-ports" && serverReply!.DefaultPorts.Length > 0)
        { var reset = new Button { Content = "Порты по умолчанию на сервере" }; reset.Click += (_, _) => text!.Text = serverReply.DefaultPorts; panel.Children.Add(reset); }
        if (operation == "set-password")
        { var generate = new Button { Content = "Сгенерировать пароль" }; generate.Click += (_, _) => secret!.Password = ClientAdministration.GeneratePassword(); panel.Children.Add(generate); }
        string action = operation switch { "delete" => "Удалить клиента", "unbind" => "Отвязать устройство", "activate" => "Активировать", "deactivate" => "Отключить", _ => "Сохранить" };
        var dialog = ClientDialog(title, panel, action); AdminOperation? request = null;
        ValidateForm(dialog, () =>
        {
            if (operation == "set-password") ClientAdministration.ValidatePassword(secret!.Password, target.MainPassword, serverReply!.Clients.Select(c => c.Password));
            try { request = AdminOperation.Client(operation, selected.Password, secret?.Password ?? text?.Text ?? ""); }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                throw new ProfileEditException(operation switch
                {
                    "set-label" => "Название должно содержать не более 40 символов без перевода строки.",
                    "set-expiry" => "Укажите целое число дней от 0 до 365. Ноль означает бессрочный доступ.",
                    "set-ports" => "Укажите три порта через запятую: DTLS, WG и локальный порт. Каждый — целое число от 1 до 65535.",
                    "set-hash" => "Введите до четырёх VK-хешей или ссылок звонков через запятую. Чтобы удалить набор, оставьте поле пустым.",
                    "set-password" => "Нужен пароль из 16 символов: латинские буквы и цифры из совместимого алфавита. Символы I, O, i, l, o, 0 и 1 не поддерживаются.",
                    _ => "Проверьте выбранного клиента и обновите список."
                });
            }
        });
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (secret != null) secret.Password = "";
            var resultMutation = await ServerCallAsync(target, request!);
            await AfterServerMutationAsync(resultMutation, target);
        }
        finally { if (secret != null) secret.Password = ""; }
    }
    private async Task ExportServerClientAsync()
    {
        var selected = SelectedServerClient(); var target = ServerTarget();
        if (!await ConfirmAsync("Экспортировать клиента?", "Файл содержит пароль клиента и VK-хеши. Передавайте его только получателю. SSH-доступ и главный пароль в него не входят.", "Выбрать файл")) return;
        var picker = SavePicker("Clients", "TARVIS-client");
        picker.FileTypeChoices.Add("Запись клиента TARVIS", new List<string> { ".wdtt" });
        var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync()); if (file == null) return;
        var result = await ServerCallAsync(target, AdminOperation.Client("details", selected.Password));
        await LocalDocuments.WriteAsync(file.Path, result.Client!.Export(), overwrite: true);
        ShowSuccess("Запись клиента сохранена в .wdtt.");
    }
    private async Task ImportServerClientAsync()
    {
        var target = ServerTarget(); var picker = OpenPicker("Clients"); picker.FileTypeFilter.Add(".wdtt");
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync()); if (file == null) return;
        var imported = TransferDocuments.DecodeClient(await LocalDocuments.ReadAsync(file.Path));
        var state = await ServerCallAsync(target, AdminOperation.List());
        if (imported.Limits.HasState && !state.ClientLimitsSupported) throw new ProfileEditException("Файл содержит квоту или ограничения скорости. Сначала обновите сервер: перенос без этих ограничений запрещён.");
        var ports = new TextBox { Header = "Порты на сервере: DTLS,WG,LOCAL", Text = state.DefaultPorts };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Paragraph($"Сервер: {target.Host}:{target.Port}\nКлиент: {new Redactor([imported.Password, imported.Hashes]).Clean(imported.Label)}"));
        panel.Children.Add(Paragraph("Будет создан клиент с паролем, хешами, названием, сроком и состоянием из файла. Существующая запись с таким паролем не перезаписывается. Квота, её расход и ограничения скорости сохраняются. История устройств и обычная статистика переносятся отдельным файлом состояния.")); panel.Children.Add(ports);
        if (imported.Limits.HasState) panel.Children.Add(ClientLimitsInformation(imported.Limits));
        var dialog = ClientDialog("Импортировать клиента на сервер?", panel, "Импортировать"); AdminOperation? operation = null;
        ValidateForm(dialog, () => { try { operation = AdminOperation.Import(imported, ports.Text, state.ClientLimitsSupported); } catch (ArgumentException) { throw new ProfileEditException("Укажите три корректных порта через запятую."); } });
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var result = await ServerCallAsync(target, operation!); await AfterServerMutationAsync(result, target);
    }
}

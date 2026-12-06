using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Protocol;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private static string ApplicationVersion => typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
    private static string ApplicationReleaseDate => typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "ReleaseDate").Value!;
    private FrameworkElement? proxySettings, proxyCredentials, managedControls, managedEmpty, customDnsRow, routingRulesRow, exportCard, profileManagementCard, manualHashFields, manualConnectionFields, connectionPorts;
    private readonly TextBlock managedConnectionSummary = Paragraph("");
    private readonly TextBlock managedExportHint = Paragraph("Готовый профиль нельзя экспортировать в ссылку, файл или QR-код. Для переноса на другое устройство используйте ссылку и инструкции сервиса.");
    private Button? captchaButton;
    private Button? profileConnectionAction;
    private DropDownButton? selectedBackupActions;
    private readonly TextBlock profileKind = Paragraph("");
    private readonly TextBlock serverEmpty = Paragraph("");
    private readonly TextBlock backupEmpty = Paragraph("");
    private string? renderedEditState;
    private bool uiServiceAvailable = true;

    private void BuildDashboard()
    {
        gettingStarted = Card("С чего начать", "Выберите способ добавления подключения.", StartChoices());
        body.Children.Add(gettingStarted);
        serverContinue = Card("Сервер добавлен", "Получите настройки подключения с вашего сервера или откройте мастер установки TARVIS.",
            Button("Продолжить настройку сервера", () => { NavigateTo("Мой сервер"); return Task.CompletedTask; }));
        body.Children.Add(serverContinue);
        body.Children.Add(ManagedNextStep());
        connectButton = new Button { Content = "Подключить", MinWidth = 160, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        connectButton.Click += async (_, _) => await ToggleConnectionAsync();
        var hero = new StackPanel { Spacing = 12 }; hero.Children.Add(dashboardState); hero.Children.Add(dashboardProfile);
        hero.Children.Add(connectionExplanation);
        var connectionActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        connectionActions.Children.Add(connectButton);
        connectionActions.Children.Add(Button("Параметры подключения", () => { NavigateTo("Параметры профиля"); return Task.CompletedTask; }));
        hero.Children.Add(connectionActions);
        hero.Children.Add(dashboardHint);
        connectionDetails = Button("Открыть журнал", () => { NavigateTo("Журнал"); return Task.CompletedTask; });
        hero.Children.Add(connectionDetails);
        captchaButton = Button("Открыть CAPTCHA", OpenCaptchaAsync); hero.Children.Add(captchaButton);
        connectionHero = Card("", "", hero); body.Children.Add(connectionHero);
        BuildProxySharingCard();
        BuildVpnSharingStatus();
        connectionSummary = Details("Режим и правила подключения", dashboardMode, dashboardNetwork, dashboardRoute,
            Button("Настроить правила VPN", () => { NavigateTo("Правила VPN"); return Task.CompletedTask; }));
        body.Children.Add(connectionSummary);
        addConnectionAction = Button("Добавить другое подключение", AddConnectionAsync);
        body.Children.Add(addConnectionAction);
        body.Children.Add(OptionalActions("tunnel"));
        body.Children.Add(OptionalActions("about"));
    }
    private FrameworkElement? profileHashSettings;
    private readonly TextBlock captchaExplanation = Paragraph("Автоматическая CAPTCHA имеет ручной резерв. Параметры ВК относятся только к выбранному профилю.");
    private void BuildProfileEditor()
    {
        manualHashFields = hashes;
        hashAccountButton = Button("Аккаунт и хеши ВК", OpenVkAccountAsync);
        hashAccountButton.Visibility = Visibility.Collapsed;
        Help(hashAccountButton, "Открыть аккаунт этого профиля: применить сохранённые ВК-хеши или получить новые после подтверждения.");
        var fields = new StackPanel { Spacing = 10 }; fields.Children.Add(TwoColumns(name, host)); fields.Children.Add(password); manualConnectionFields = fields;
        AddCard("Данные подключения", "", profileKind, managedConnectionSummary, manualConnectionFields,
            profileHashSettings = Details("ВК-хеши подключения", manualHashFields, hashAccountButton, ProfileActionControls(), OptionalActions("profile"),
                Details("Проверка сохранённых хешей", HashCheckControls())));
        profileConnectionAction = Primary("Открыть подключение", async () =>
        {
            NavigateTo("Подключение");
            await RevealTargetAsync(proxySharingCard?.Visibility == Visibility.Visible ? proxySharingCard :
                vpnSharingStatus?.Visibility == Visibility.Visible ? vpnSharingStatus : connectionHero);
        });
        Help(profileConnectionAction, "Показать действующее подключение. Для прокси здесь находятся адреса, ссылки и QR-коды для компьютера и других устройств.");
        AddCard("Что подключать", "VPN защищает трафик Windows. Прокси используется только программами, в которых он отдельно настроен.", mode, profileConnectionAction);
        proxySettings = ProxySettingsView(); body.Children.Add(proxySettings);
        vpnSharingSettings = VpnSharingSettingsView(); body.Children.Add(vpnSharingSettings);
        AddCard("Режим ВК", "", VkModeControls());
        var workerControls = new StackPanel { Spacing = 4 }; workerControls.Children.Add(workers); workerControls.Children.Add(workerLimit);
        body.Children.Add(Details("Дополнительные параметры подключения",
            workerControls, captchaMode, vkCalls, captchaExplanation,
            connectionPorts = Details("Порты сервера", TwoColumns(dtls, wg), local),
            Details("Транспорт и совместимость", stream, sni, TwoColumns(experiment, fingerprint), hashFallback, configFirst)));
        profileManagementCard = Details("Копирование и удаление",
            ActionRow("Копировать в другой профиль", "Содержимое выбранного назначения будет заменено после подтверждения.", "Копировать", CopyProfileAsync),
            ActionRow("Очистить текущий профиль", "Удалить параметры и локальный SSH-доступ после подтверждения.", "Очистить", ClearProfileAsync));
        body.Children.Add(profileManagementCard);
    }
    private void BuildTransferPage()
    {
        import.MinHeight = 70; import.TextWrapping = TextWrapping.Wrap;
        importDescription = Paragraph(""); importAction = Primary("Импортировать подключение", ImportAsync);
        AddCard("Вставить ссылку", "Вставьте ссылку подключения или активации и нажмите «Импортировать». Если у вас файл или изображение QR, используйте блок ниже.", importDescription, import, importAction);
        body.Children.Add(Details("Файл или QR-код",
            Paragraph("Это другие способы добавления: поле ссылки заполнять не нужно. При первом открытии будет показана папка «Загрузки», затем — последняя выбранная для этого типа файлов."),
            TwoColumns(Button("Открыть файл .wdtt", OpenTransferAsync), Button("Прочитать QR из изображения", ImportQrAsync))));
        RefreshImportPresentation();
        exportCard = Card("Передать подключение", "Ссылка, QR-код и файл содержат пароль подключения и VK-хеши. Выберите получателя перед передачей.",
            ActionRow("Ссылка подключения", "Скопировать параметры выбранного профиля.", "Копировать ссылку", () => ExportAsync(false)),
            ActionRow("Файл подключения", "Сохранить подключение в формате .wdtt.", "Сохранить файл", () => ExportAsync(true)),
            ActionRow("QR-код", "Показать код в отдельном окне и сохранить изображение.", "Показать QR", ShowQrAsync));
        body.Children.Add(exportCard); body.Children.Add(managedExportHint);
    }
    private void BuildSettingsPage()
    {
        var theme = new ComboBox { Header = "Тема оформления", ItemsSource = new[] { "Как в Windows", "Светлая", "Тёмная" }, SelectedIndex = 0, MaxWidth = 280, HorizontalAlignment = HorizontalAlignment.Left };
        theme.SelectionChanged += (_, _) => ((FrameworkElement)Content).RequestedTheme = theme.SelectedIndex switch { 1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default };
        theme.SelectedIndex = (int)((FrameworkElement)Content).RequestedTheme;
        theme.SelectionChanged += (_, _) =>
        {
            try { using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\Tarvis\\Appearance"); key?.SetValue("Theme", theme.SelectedIndex); }
            catch { notice.Text = "Тема применена. Сохранить настройку оформления не удалось."; }
        };
        AddCard("Обратная связь", "", Button("Сообщить об ошибке или предложить улучшение", OpenIssueChooserAsync));
        AddCard("Оформление", "Используйте тему Windows или выберите оформление приложения.", theme);
        AddCard("Автозапуск", "", StartupControl());
        AddCard("Сохранённые настройки подключений", "Загрузите последние настройки с этого компьютера, если они изменились вне текущего окна.",
            Paragraph("Несохранённые изменения будут заменены после подтверждения."),
            Button("Загрузить сохранённые настройки", ReloadProfilesAsync));
        AddCard("Обновления", "Приложение проверяет выпуски на GitHub и предлагает обновление. Перед установкой проверяются подлинность, версия и содержимое пакета. Установка — только с вашего подтверждения.",
            automaticUpdates, updateInterval, updateChannel, updateCheckStatus,
            ActionRow("Новая версия", "Проверить доступные обновления приложения.", "Проверить обновления", CheckApplicationUpdatesAsync),
            Details("Другие действия",
                ActionRow("Страница релизов", "Открыть опубликованные версии в браузере.", "Открыть", OpenReleasesPageAsync),
                ActionRow("Скачанное обновление", "Удалить пакет для повторного скачивания; профили сохраняются.", "Удалить пакет", DiscardUpdateAsync)));
        applicationInformationCard = Card("О приложении", "TARVIS для Windows", Paragraph("Автор: Ivan4537"), Paragraph($"Версия {ApplicationVersion} · {ApplicationReleaseDate}"),
            Paragraph("Целевые системы: Windows 10 (1809 и новее) и Windows 11, x64."),
            new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational,
                Title = "TARVIS и WDTT Plus", Message = SharedServerInformation });
        body.Children.Add(applicationInformationCard);
        body.Children.Add(OptionalActions("tunnel")); body.Children.Add(OptionalActions("about"));
        body.Children.Add(Button("Обновить возможности сервиса", RefreshOptionalActionsAsync));
    }
    private void BuildBackupsPage()
    {
        pendingBackupDescription = Paragraph("");
        pendingBackupCard = Card("Открытая копия сервера", "Файл хранится в памяти до успешного восстановления, нажатия «Убрать файл» или закрытия приложения.",
            pendingBackupDescription,
            TwoColumns(Primary("Продолжить восстановление", RestorePendingBackupAsync), Button("Убрать файл", () => { ClearPendingDocument(); notice.Text = "Файл убран. Данные сервера не менялись."; return Task.CompletedTask; })));
        body.Children.Add(pendingBackupCard); RefreshImportPresentation();
        selectedBackupActions = new DropDownButton { Content = "Выбранная копия", Flyout = BackupActionsMenu() };
        AddCard("Копии на сервере", "Выберите копию для проверки, скачивания или восстановления. Перед восстановлением будет показан план замены.",
            TwoColumns(Primary("Обновить список", RefreshBackupsAsync), More("Создание и расписание", ("Создать резервную копию", CreateBackupAsync), ("Настроить расписание", ConfigureBackupsAsync))),
            backupStatus, selectedBackupActions, backupEmpty, BackupTableView());
        body.Children.Add(Details("Восстановление из файла",
            Paragraph("Зашифрованная копия .wdtt из Windows или Android. Потребуется пароль файла; сервер меняется только после просмотра плана и подтверждения."),
            Button("Выбрать файл резервной копии", RestoreBackupFileAsync)));
    }
    private void BuildMaintenancePage()
    {
        AddCard("Настройки сервера", "Здесь меняются настройки вашего Linux-сервера.",
            ActionRow("Настройки и трафик", "Просмотреть текущие параметры и счётчики.", "Открыть", ShowServerSettingsAsync),
            ActionRow("Изменить настройки", "DNS, лимит клиентов и параметры новых ссылок.", "Изменить", EditServerSettingsAsync),
            ActionRow("Внешний адрес", "Повторно определить публичный IPv4 сервера.", "Обновить IP", () => ServerMaintenanceAsync("refresh-public-ip")));
        AddCard("Обслуживание", "Каждая операция показывает последствия и требует подтверждения.",
            ActionRow("Истёкшие записи", "Удалить клиентов, у которых закончился срок хранения.", "Очистить", () => ServerMaintenanceAsync("cleanup-expired")),
            ActionRow("Устройства без владельца", "Удалить устройства, не принадлежащие клиентам.", "Очистить", () => ServerMaintenanceAsync("cleanup-orphans")));
        body.Children.Add(Details("Операции, затрагивающие всех клиентов",
            ActionRow("Счётчики трафика", "Обнуление нельзя отменить этой командой.", "Сбросить", () => ServerMaintenanceAsync("reset-traffic")),
            ActionRow("Перезапуск сервера", "Действующие подключения будут прерваны.", "Перезапустить", () => ServerMaintenanceAsync("restart"))));
    }
    private void RefreshUiState(bool? serviceUnavailable = null)
    {
        if (profiles == null) return;
        RefreshVkMode();
        RefreshProxySettings();
        RefreshVpnSharingSettings();
        if (serviceUnavailable is { } unavailable) uiServiceAvailable = !unavailable;
        var p = profiles.Profiles[profiles.SelectedSlot];
        bool completedOtherHashCheck = snapshot is { State: "hash_check_complete" } && snapshot.Slot != profiles.SelectedSlot;
        bool compactSharing = HasSharingProgress && snapshot?.State is "connecting" or "vpn_ready";
        if (uiServiceAvailable && snapshot is { } serviceState)
            status.Text = completedOtherHashCheck ? StatusText.State("disconnected") :
                compactSharing && stoppingConnection ? "Отключаемся…" : ConnectionPresentation.HeaderStateLabel(serviceState);
        RefreshProfileNavigation(p.Managed);
        RefreshHotspotClients();
        RefreshTray();
        RefreshProxySharingCard();
        RefreshVpnSharingStatus();
        RefreshHotspotButtons();
        string edit = dirty ? "Есть изменения" : "";
        if (renderedEditState != edit) { renderedEditState = edit; editState.Text = edit; }
        bool ready = uiServiceAvailable && snapshot?.State is "vpn_ready" or "proxy_ready";
        if (profileConnectionAction != null)
        {
            profileConnectionAction.Visibility = uiServiceAvailable && ConnectionPresentation.CanStopRuntime(snapshot) ? Visibility.Visible : Visibility.Collapsed;
            profileConnectionAction.Content = snapshot?.State == "proxy_ready" ? "Адреса и QR-коды прокси" : "Открыть подключение";
        }
        if (probeButton != null) probeButton.IsEnabled = !busy && ready;
        bool hasHashes = !string.IsNullOrWhiteSpace(hashes.Password);
        if (hashCheckButton != null) hashCheckButton.IsEnabled = !busy && !p.VkTeams && uiServiceAvailable && hasHashes && HashCheckPresentation.CanStart(snapshot);
        hashCheckHint.Text = !uiServiceAvailable ? "Для проверки нужна работающая служба подключения." : !hasHashes ? "Сначала добавьте VK-хеши в этот профиль." : HashCheckPresentation.Availability(snapshot);
        RenderHashCheckResults();
        probeHint.Text = !uiServiceAvailable ? "Для проверки нужна работающая служба подключения. Диагностический отчёт можно сохранить ниже." : !ready ? "Сначала подключите VPN или прокси и дождитесь готовности. Затем здесь можно проверить интернет. Отчёт можно сохранить и без подключения." :
            $"Проверяется действующее подключение{(snapshot?.Slot is >= 0 and < 3 ? ": «" + profiles.Profiles[snapshot.Slot.Value].DisplayName + "»" : "")}. Несохранённые правки в форме на эту проверку не влияют.";
        dashboardState.Text = !uiServiceAvailable ? LocalServiceAccess.Title(serviceAccessCode) : status.Text;
        dashboardState.Visibility = compactSharing ? Visibility.Collapsed : Visibility.Visible;
        int? activeSlot = snapshot?.Slot;
        dashboardProfile.Text = uiServiceAvailable && activeSlot is >= 0 and < 3 && ConnectionPresentation.CanStopRuntime(snapshot)
            ? $"Активный профиль: {profiles.Profiles[activeSlot.Value].DisplayName}" : $"Выбран профиль: {p.DisplayName}";
        dashboardMode.Text = p.Mode == "vpn" ? "Системный VPN" : $"Локальный прокси · {p.Mode}";
        dashboardNetwork.Text = ready ? $"Подключение активно · {(snapshot!.InterfaceType == "Wireless80211" ? "Wi-Fi" : snapshot.InterfaceType == "Ethernet" ? "проводная сеть" : "сеть не определена")}" : "";
        dashboardNetwork.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        dashboardRoute.Text = p.Mode != "vpn" ? "Локальный прокси не меняет маршруты Windows." : RoutingPresentation.Description(RoutingPresentation.Code(p.Routing));
        bool active = ConnectionPresentation.CanStopRuntime(snapshot);
        bool sameSlot = activeSlot == profiles.SelectedSlot;
        bool empty = !ConnectionPresentation.HasConnection(p);
        bool setupChoices = empty && (!OwnerInterface || p.Server == null);
        if (gettingStarted != null) gettingStarted.Visibility = setupChoices ? Visibility.Visible : Visibility.Collapsed;
        if (startServerChoice != null) startServerChoice.Visibility = OwnerInterface ? Visibility.Visible : Visibility.Collapsed;
        if (serverContinue != null) serverContinue.Visibility = OwnerInterface && empty && p.Server != null ? Visibility.Visible : Visibility.Collapsed;
        bool setupNeeded = NeedsManagedSetup(p);
        if (connectionHero != null) connectionHero.Visibility = active || !empty && !setupNeeded ? Visibility.Visible : Visibility.Collapsed;
        if (connectionSummary != null) connectionSummary.Visibility = !empty ? Visibility.Visible : Visibility.Collapsed;
        if (addConnectionAction != null) addConnectionAction.Visibility = setupChoices ? Visibility.Collapsed : Visibility.Visible;
        string missing = ConnectionPresentation.Missing(p);
        string summary = ConnectionPresentation.Summary(snapshot);
        connectionExplanation.Text = !uiServiceAvailable ? LocalServiceAccess.Message(serviceAccessCode) :
            connectionRequestInFlight ? "Запускаем подключение и проверяем доступ…" :
            active && !sameSlot ? "Сейчас подключён другой профиль. Можно переключиться на выбранный или отключить его верхней кнопкой." :
            !active && missing.Length > 0 ? missing : !active && p.Managed ? "Профиль готов к подключению. Нажмите «Подключить»; доступ будет проверен автоматически." : snapshot?.State == "disconnected" || completedOtherHashCheck ? "Нажмите «Подключить», чтобы запустить выбранный профиль." :
            ManagedProfiles.Redaction(p).Clean(summary);
        connectionExplanation.Visibility = compactSharing && (connectionRequestInFlight ||
            sameSlot && summary == VpnSharingPolicy.Progress(snapshot!.Sharing)) ? Visibility.Collapsed : Visibility.Visible;
        dashboardHint.Text = dirty ? "При подключении текущие правки будут сохранены." : "";
        dashboardHint.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        if (headerDisconnect != null)
        {
            bool cancelSharing = compactSharing && snapshot?.Sharing?.Code != "stopping_hotspot" && !HashCheckPresentation.HasResults(snapshot);
            bool canCancelConnection = connectionRequestInFlight || cancelSharing;
            headerDisconnect.Visibility = currentSection == "Подключение" && setupNeeded && !active && !connectionRequestInFlight
                ? Visibility.Collapsed : Visibility.Visible;
            headerDisconnect.Content = canCancelConnection ? "Отменить" : !active && setupNeeded ? ManagedSetupLabel() : ConnectionPresentation.RuntimeAction(snapshot);
            headerDisconnect.IsEnabled = snapshot?.State != "other_user_active" && !stoppingConnection && (connectionRequestInFlight || active || !busy && vaultAvailable && (setupNeeded || uiServiceAvailable && !empty));
            Help(headerDisconnect, connectionRequestInFlight ? "Отменить текущую попытку подключения." :
                cancelSharing ? "Отменить подготовку раздачи и остановить VPN TARVIS." : active && HashCheckPresentation.HasResults(snapshot) ? "Остановить проверку сохранённых VK-хешей." : active ? "Остановить действующее подключение." : setupNeeded ? "Продолжить настройку выбранного профиля. Следующее действие показано на главном экране." : "Подключить выбранный профиль. Несохранённые параметры будут сохранены перед запуском.");
        }
        if (connectButton != null)
        {
            connectButton.Content = connectionRequestInFlight ? "Отменить" : active && !sameSlot ? "Переключить профиль" : !active && setupNeeded ? ManagedSetupLabel() : ConnectionPresentation.RuntimeAction(snapshot);
            connectButton.IsEnabled = snapshot?.State != "other_user_active" && !stoppingConnection && (connectionRequestInFlight || active && sameSlot || !busy && vaultAvailable && uiServiceAvailable);
            connectButton.Visibility = compactSharing && (sameSlot || connectionRequestInFlight) || active && !sameSlot && setupNeeded
                ? Visibility.Collapsed : Visibility.Visible;
            Help(connectButton, connectionRequestInFlight ? "Отменить текущую попытку подключения." : active && sameSlot && HashCheckPresentation.HasResults(snapshot) ? "Остановить проверку сохранённых VK-хешей." : active && sameSlot ? "Остановить действующее подключение." : active ? "Остановить другой профиль и подключить выбранный с сохранением текущих правок." : "Подключить выбранный профиль. Доступ к управляемому профилю проверяется перед запуском.");
        }
        if (connectionDetails != null) connectionDetails.Visibility = snapshot?.State == "error" ? Visibility.Visible : Visibility.Collapsed;
        if (requestCancel != null) requestCancel.Visibility = !WaitingForUserInput && busy && !connectionRequestInFlight && !updateInstalling ? Visibility.Visible : Visibility.Collapsed;
        RefreshConnectionHeader();
        ShowOperationProgress(!WaitingForUserInput && (busy || stoppingConnection || ConnectionPresentation.InProgress(snapshot?.State) || HasSharingProgress));
        bool serverSaved = !p.Managed && p.Server != null;
        serverOverview.Text = p.Managed ? "Этот профиль управляется сервисом. Для своего сервера выберите или добавьте обычный профиль." :
            serverSaved ? $"SSH-доступ сохранён: {p.Server!.Host}:{p.Server.Port}. Теперь можно получить подключение или открыть инструменты сервера." :
            "Сохраните SSH-адрес, учётные данные и главный пароль TARVIS. Ключ сервера приложение получит само и предложит подтвердить.";
        if (serverSetupSteps != null) serverSetupSteps.Visibility = serverSaved ? Visibility.Visible : Visibility.Collapsed;
        if (serverTools != null) serverTools.Visibility = serverSaved ? Visibility.Visible : Visibility.Collapsed;
        profileKind.Text = p.Managed ? "Подключение добавлено по ссылке. Адрес и пароль обновляются сервисом. Режим VPN, количество потоков и другие настройки этого компьютера можно менять ниже." :
            p.VkTeams ? "Для ручного подключения нужны адрес и пароль TARVIS от владельца сервера. В режиме «Без аккаунта» ВК-хеши не нужны." :
            "Для ручного подключения нужны адрес, пароль TARVIS и VK-хеши от владельца сервера. Название задаётся для вашего удобства.";
        managedConnectionSummary.Text = p.Managed ? $"{p.DisplayName} · {p.Connection.Host}" : "";
        managedConnectionSummary.Visibility = p.Managed ? Visibility.Visible : Visibility.Collapsed;
        if (manualConnectionFields != null) manualConnectionFields.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        if (connectionPorts != null) connectionPorts.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        if (exportCard != null) exportCard.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        RefreshTransferNavigation(p);
        managedExportHint.Visibility = p.Managed ? Visibility.Visible : Visibility.Collapsed;
        if (profileManagementCard != null) profileManagementCard.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        if (proxySettings != null) proxySettings.Visibility = mode.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        routingRules.IsReadOnly = routingMode.SelectedIndex == 0;
        routingRules.Opacity = routingMode.SelectedIndex == 0 ? .65 : 1;
        RefreshApplicationRouting();
        RefreshStartupControls();
        RefreshServerDiagnosticControls();
        RefreshDnsPresentation();
        if (managedControls != null) managedControls.Visibility = p.Managed ? Visibility.Visible : Visibility.Collapsed;
        if (managedEmpty != null) managedEmpty.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        if (profileActionControls != null) profileActionControls.Visibility = p.Managed ? Visibility.Visible : Visibility.Collapsed;
        if (manualHashFields != null) manualHashFields.Visibility = p.Managed ? Visibility.Collapsed : Visibility.Visible;
        RefreshManagedActionControls();
        RefreshManagedNextStep();
        RefreshProfileStatusNotice();
        RefreshApplicationUpdateNotice();
        RefreshDiagnosticsPresentation();
        foreach (var (placement, panel) in optionalPanels.Where(x => x.Placement is "profile" or "tunnel")) panel.Visibility = !p.Managed && optionalActions?.Any(a => a.Placement == placement) == true ? Visibility.Visible : Visibility.Collapsed;
        if (captchaButton != null) { captchaButton.Visibility = snapshot?.PendingCaptchas > 0 ? Visibility.Visible : Visibility.Collapsed; captchaButton.Content = $"Открыть CAPTCHA · {snapshot?.PendingCaptchas}"; }
        serverEmpty.Text = serverReply == null ? "Список ещё не загружен. Настройте SSH-доступ и нажмите «Обновить список»." : serverReply.Clients.Count == 0 ? "На сервере пока нет клиентов. Создайте первого клиента." : "";
        if (selectedClientActions != null) selectedClientActions.IsEnabled = !busy && serverClients.SelectedIndex >= 0;
        if (serverReply != null && serverReply.Clients.Count > 0 && visibleClientIndices.Length == 0) serverEmpty.Text = "Клиенты не найдены. Измените запрос поиска.";
        serverEmpty.Visibility = serverEmpty.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selectedBackupActions != null) selectedBackupActions.IsEnabled = !busy && serverBackups.SelectedIndex >= 0;
        backupEmpty.Text = backupReply == null ? "Список ещё не загружен." : backupReply.Copies.Count == 0 ? "Резервных копий пока нет. Создайте первую копию." : "";
        backupEmpty.Visibility = backupEmpty.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

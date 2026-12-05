using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Protocol;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly NavigationView navigation = new();
    private InfoBar? notification;
    private readonly Dictionary<string, StackPanel> pages = [];
    private readonly Dictionary<string, NavigationViewItem> destinations = [];
    private NavigationViewItem? connectionsNavigation, serverNavigation, routingNavigation, diagnosticsNavigation;
    private (bool Managed, bool Owner, bool HasServer)? navigationPresentation;
    private readonly TextBlock pageTitle = new() { FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock pageDescription = Paragraph("");
    private readonly TextBlock editState = Paragraph("");
    private readonly ProgressBar operationProgress = new() { IsIndeterminate = false, Visibility = Visibility.Collapsed, Height = 3 };
    private readonly TextBlock operationCaption = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 4, 16, 4), Visibility = Visibility.Collapsed };
    private readonly TextBlock dashboardState = new() { FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock dashboardProfile = Paragraph("");
    private readonly TextBlock dashboardMode = Paragraph("");
    private readonly TextBlock dashboardRoute = Paragraph("");
    private readonly TextBlock dashboardNetwork = Paragraph("");
    private readonly TextBlock dashboardHint = Paragraph("");
    private Button? connectButton, headerDisconnect, requestCancel, paneToggleButton;
    private string currentSection = "Подключение";
    private bool navigating;
    private bool navigationPaneUpdateQueued;
    private bool connectionRequestInFlight;
    private CancellationTokenSource? connectionCancellation;
    private readonly ConnectionNoticeState connectionNotices = new();
    private bool renderingConnectionNotice;

    private void BuildShell()
    {
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Tarvis.ico"));
        var root = (Grid)XamlReader.Load("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>");
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Tarvis\\Appearance");
            if (key?.GetValue("Theme") is int theme && theme is >= 0 and <= 2) root.RequestedTheme = (ElementTheme)theme;
        }
        catch { /* Default follows Windows when the preference is unavailable. */ }
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(BuildConnectionHeader());

        var saveKeys = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.S, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        saveKeys.Invoked += async (_, e) =>
        {
            e.Handled = true;
            if (activeDialog != null) return;
            await RunAsync(() => { SaveProfile(); return Task.CompletedTask; }, "Сохранить профиль");
        };
        root.KeyboardAccelerators.Add(saveKeys);
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        navigation.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.Auto;
        // The default toggle overlays Content in minimal mode. Keep it in the header.
        navigation.IsPaneToggleButtonVisible = false;
        navigation.DisplayModeChanged += (_, _) => QueueNavigationPaneUpdate();
        navigation.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => QueueNavigationPaneUpdate());
        navigation.SizeChanged += (_, e) =>
        { if (e.NewSize.Width != e.PreviousSize.Width) QueueNavigationPaneUpdate(); };
        navigation.PaneClosed += (_, _) => QueueNavigationPaneUpdate();
        navigation.PaneClosing += (_, e) =>
        {
            // A light-dismiss requested by the old overlay can arrive after
            // maximizing. The wide layout has no closed/compact pane.
            if (NavigationPaneIsExpanded()) e.Cancel = true;
        };
        // A drawer keeps nested destinations in one visual tree at narrow widths.
        navigation.ExpandedModeThresholdWidth = 1050; navigation.CompactModeThresholdWidth = 1050;
        navigation.OpenPaneLength = 280; navigation.IsSettingsVisible = false;
        InitializeWindowPlacement();
        navigation.MenuItems.Add(Destination("Подключение"));
        connectionsNavigation = Group("Подключения", "Параметры профиля", "Импорт и экспорт", "Доступ и хеши");
        navigation.MenuItems.Add(connectionsNavigation);
        serverNavigation = Group("Свой сервер", "Мой сервер", "Клиенты сервера", "Профиль владельца", "SSH-доступ", "Резервные копии", "Обслуживание", "Установка сервера");
        navigation.MenuItems.Add(serverNavigation);
        routingNavigation = Group("Правила сети", "Правила VPN", "Доверенные сети");
        diagnosticsNavigation = Group("Диагностика", "Состояние подключения", "Приложение и устройство", "Диагностика сервера", "Журнал");
        navigation.MenuItems.Add(routingNavigation); navigation.MenuItems.Add(diagnosticsNavigation);
        navigation.PaneFooter = BuildNavigationFooter();
        navigation.ItemInvoked += (_, e) =>
        {
            if (e.InvokedItemContainer is NavigationViewItem { MenuItems.Count: > 0 } group)
                InvokeNavigationGroup(group);
        };
        var workspace = new Grid();
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        // Use the native message area, which measures wrapped text and reserves
        // its bottom padding even when an action button occupies another row.
        var message = notification = new InfoBar { IsOpen = notice.Text.Length > 0, IsClosable = true, Message = notice.Text, Margin = new Thickness(20, 8, 20, 0) };
        notice.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            message.ActionButton = null;
            message.Message = notice.Text;
            if (!renderingConnectionNotice) connectionNotices.Release();
            message.IsOpen = notice.Text.Length > 0;
        });
        message.CloseButtonClick += (_, _) => notice.Text = "";
        BuildProfileStatusNotice();
        BuildApplicationUpdateNotice();
        var messages = new StackPanel(); messages.Children.Add(message); messages.Children.Add(managedProfileNotice); messages.Children.Add(applicationUpdateNotice);
        workspace.Children.Add(messages);
        // A finite viewport owns the width. Expanders cannot change it during measure.
        var contentHost = new Grid(); contentHost.Children.Add(body);
        contentHost.SizeChanged += (_, e) => body.Width = Math.Min(1060, e.NewSize.Width);
        contentScroll.Content = contentHost; contentScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        contentScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(contentScroll, 2); workspace.Children.Add(contentScroll);
        var editBar = new Grid { Padding = new Thickness(20, 10, 20, 10), ColumnSpacing = 12 };
        editBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        editBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); editBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var editHelp = Paragraph("Изменения применяются при следующем подключении."); editHelp.VerticalAlignment = VerticalAlignment.Center; editHelp.FontSize = 12;
        editBar.Children.Add(editHelp);
        var discard = Button("Отменить правки", ReloadProfilesAsync); Grid.SetColumn(discard, 1); editBar.Children.Add(discard);
        var save = Primary("Сохранить профиль", () => { SaveProfile(); return Task.CompletedTask; }); Grid.SetColumn(save, 2); editBar.Children.Add(save);
        Help(save, "Сохранить текущие параметры профиля. Сочетание клавиш: Ctrl+S.");
        editBar.Visibility = Visibility.Collapsed;
        editState.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => editBar.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed);
        Grid.SetRow(editBar, 3); workspace.Children.Add(editBar);
        navigation.Content = workspace; Grid.SetRow(navigation, 1); root.Children.Add(navigation); Content = root;
        navigation.SelectionChanged += (_, e) =>
        {
            if (navigating || e.SelectedItem is not NavigationViewItem { Tag: string section } item) return;
            if (item.MenuItems.Count > 0)
                DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(navigation.SelectedItem, item) && item.IsExpanded) NavigateTo(section); });
            else ShowSection(section);
        };
        navigation.Loaded += (_, _) => { NavigateTo(currentSection); QueueNavigationPaneUpdate(); };
        var changes = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        changes.Tick += (_, _) => RefreshUiState(); changes.Start(); Closed += (_, _) => changes.Stop();
    }

    private bool NavigationPaneIsExpanded() => navigation.IsLoaded &&
        navigation.DisplayMode == NavigationViewDisplayMode.Expanded &&
        // ActualWidth can still describe the previous layout while the pane
        // is closing. The current client size also permits shrinking normally.
        AppWindow.ClientSize.Width >= navigation.ExpandedModeThresholdWidth * (navigation.XamlRoot?.RasterizationScale ?? 1);

    private void QueueNavigationPaneUpdate()
    {
        if (navigationPaneUpdateQueued || closing) return;
        // DisplayModeChanged runs inside WinUI's adaptive layout. Let its
        // pending pane/overlay changes finish before opening the wide pane.
        navigationPaneUpdateQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            navigationPaneUpdateQueued = false;
            if (closing || !navigation.IsLoaded) return;
            bool expanded = NavigationPaneIsExpanded();
            if (expanded && !navigation.IsPaneOpen) navigation.IsPaneOpen = true;
            // Keep a recovery toggle visible until the pane is actually open.
            paneToggleButton!.Visibility = expanded && navigation.IsPaneOpen ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    private NavigationViewItem Destination(string label)
    {
        var item = new NavigationViewItem { Content = label, Tag = label };
        item.Icon = OutlineIcon(label);
        Help(item, PageDescription(label));
        destinations.Add(label, item); return item;
    }
    private void RefreshTransferNavigation(Profile profile)
    {
        // Keep the navigation key and item container stable when the profile changes.
        const string destination = "Импорт и экспорт";
        string label = profile.Managed ? "Импорт" : destination;
        string description = profile.Managed
            ? "Добавьте подключение или откройте ссылку обновления от сервиса. Также можно импортировать файл .wdtt или QR-код."
            : PageDescription(destination);
        if (destinations.TryGetValue(destination, out var item) && !Equals(item.Content, label))
        {
            item.Content = label;
            AutomationProperties.SetName(item, label);
            Help(item, description);
        }
        if (currentSection == destination)
        {
            if (pageTitle.Text != label) pageTitle.Text = label;
            if (pageDescription.Text != description) pageDescription.Text = description;
        }
    }
    private NavigationViewItem Group(string label, params string[] children)
    {
        var parent = new NavigationViewItem { Content = label, Icon = OutlineIcon(label), Tag = children[0] };
        WireNavigationGroup(parent);
        Help(parent, PageDescription(children[0]));
        foreach (var child in children) parent.MenuItems.Add(Destination(child));
        return parent;
    }
    private void NavigateTo(string section)
    {
        section = VisibleSection(section == "Действия сервиса" ? "Доступ и хеши" : section);
        // File/protocol activation can arrive before NavigationView has generated
        // its item containers. Preserve the destination until Loaded.
        if (!navigation.IsLoaded) { ShowSection(section); return; }
        navigating = true;
        try
        {
            destinations.TryGetValue(section, out var destination);
            if (destination != null)
                foreach (var parent in navigation.MenuItems.OfType<NavigationViewItem>())
                    if (!parent.IsExpanded && parent.MenuItems.Contains(destination)) parent.IsExpanded = true;
            navigation.SelectedItem = destination; ShowSection(section);
            if (navigation.DisplayMode != NavigationViewDisplayMode.Expanded) navigation.IsPaneOpen = false;
        }
        finally { navigating = false; }
    }
    private void ShowSection(string section)
    {
        long scrollRequest = ++navigationScrollRequest;
        StopOptionalAttention();
        CloseHelpTips();
        section = section switch { "Туннель" => "Подключение", "Сервер" => "Клиенты сервера", "Маршрутизация" => "Правила VPN", "Логи" => "Журнал", "Настройки / Информация" => "Настройки", "Действия сервиса" => "Доступ и хеши", _ => section };
        section = VisibleSection(section);
        currentSection = section;
        RefreshFooterSelection();
        body.Children.Clear();
        // Each page owns its controls permanently; navigation only moves the page.
        // Editors stay intact, including unsaved fields, validation and selection.
        if (!pages.TryGetValue(section, out var page))
        {
            BuildPage(section);
            page = new StackPanel { Spacing = 12 };
            var children = body.Children.ToArray(); body.Children.Clear();
            foreach (var child in children) page.Children.Add(child);
            pages.Add(section, page);
        }
        pageTitle.Text = section; pageDescription.Text = PageDescription(section);
        body.Children.Add(pageTitle); body.Children.Add(pageDescription); body.Children.Add(page);
        if (section is "Подключение" or "Доступ и хеши") RequestProfileStatus();
        ApplyContextHelp(page);
        RefreshUiState();
        if (section is "Подключение" or "Параметры профиля" or "Настройки") _ = LoadOptionalActionsAsync();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (scrollRequest != navigationScrollRequest || closing) return;
            contentScroll.Focus(FocusState.Programmatic); contentScroll.ChangeView(null, 0, null, true);
        });
    }
    private static string PageDescription(string section) => section switch
    {
        "Подключение" => "Добавьте подключение или включите выбранный профиль.",
        "Параметры профиля" => "Адрес сервера, режим подключения и дополнительные параметры выбранного профиля.",
        "Импорт и экспорт" => "Откройте ссылку, файл .wdtt или QR-код. Подключения и резервные копии обрабатываются по своему назначению.",
        "Доступ и хеши" => "Состояние готового профиля, ВК-хеши и восстановление доступа.",
        "Приложение и устройство" => "Сведения для разбора ошибок приложения на этом компьютере.",
        "Диагностика сервера" => "Проверка собственного сервера через сохранённый SSH-доступ. Настройки сервера не меняются.",
        "Правила VPN" => "Выберите, какие адреса должны проходить через системный VPN.",
        "Доверенные сети" => "Приостанавливайте системный VPN в выбранных Wi-Fi сетях.",
        "Мой сервер" => "Добавьте свой Linux-сервер, затем настройте подключение или управляйте клиентами.",
        "Клиенты сервера" => "Управление клиентами вашего Linux-сервера. Действия относятся к выбранному клиенту.",
        "Резервные копии" => "Создание, расписание, выгрузка и восстановление копий вашего сервера.",
        "Установка сервера" => "Проверка совместимости, установка и восстановление незавершённой операции.",
        "Журнал" => "Общие события и история каждого использованного профиля.",
        "Настройки" => "Оформление приложения, обновления и сведения о версии.",
        _ => "Сведения и действия для выбранного профиля."
    };

    private void BuildPage(string section)
    {
        switch (section)
        {
            case "Подключение": BuildDashboard(); break;
            case "Параметры профиля": BuildProfileEditor(); break;
            case "Импорт и экспорт": BuildTransferPage(); break;
            case "Доступ и хеши": AddManagedControls(); break;
            case "Правила VPN": ShowRoutingSection(); break;
            case "Доверенные сети": AddTrustedWifiControls(); break;
            case "Мой сервер": BuildServerOverview(); break;
            case "Клиенты сервера": ShowServerSection(); break;
            case "Профиль владельца":
                AddCard("Владелец сервера", "Получите параметры владельца или примените их к обычному профилю подключения.",
                    ActionRow("Параметры владельца", "Просмотр пароля, портов и VK-хешей в отдельном диалоге.", "Открыть", ShowOwnerProfileAsync),
                    ActionRow("Изменить владельца", "Сохранить изменения на сервере после подтверждения.", "Изменить", EditOwnerProfileAsync),
                    ActionRow("Подключение владельца", "Перенести параметры в выбранный профиль без автоматического запуска туннеля.", "Применить к профилю", ApplyOwnerProfileAsync)); break;
            case "SSH-доступ":
                AddCard("Доступ к серверу", "Адрес, учётные данные и проверенный ключ хоста хранятся отдельно для каждого обычного профиля.",
                    ActionRow("Настроить подключение", "SSH-пароль или закрытый ключ и главный пароль TARVIS.", "Настроить", ConfigureServerAsync),
                    ActionRow("Удалить сохранённый доступ", "Удаление только на этом компьютере после подтверждения.", "Удалить доступ", ForgetServerAsync)); break;
            case "Резервные копии": BuildBackupsPage(); break;
            case "Обслуживание": BuildMaintenancePage(); break;
            case "Установка сервера":
                AddCard("Установка и обновление", "Перед изменениями приложение покажет план. При обновлении сохраняются настройки и клиенты.",
                    ActionRow("Проверить сервер", "Совместимость системы и состояние установленного TARVIS.", "Проверить", InspectDeploymentAsync),
                    ActionRow("Установить или обновить", "Выполнить проверенный план с возможностью отката.", "Открыть план", DeployServerAsync));
                AddCard("Восстановление", "Используйте после разрыва связи или незавершённого обновления.",
                    ActionRow("Незавершённая операция", "Проверить журнал и выбрать безопасное продолжение.", "Восстановить", RecoverDeploymentAsync)); break;
            case "Состояние подключения":
                BuildDiagnosticsPage(); break;
            case "Приложение и устройство": BuildSupportDiagnosticsPage(); break;
            case "Диагностика сервера": BuildServerDiagnosticsPage(); break;
            case "Журнал":
                logLevel.MaxWidth = 260; logLevel.HorizontalAlignment = HorizontalAlignment.Left;
                BuildJournalPage(); break;
            case "Настройки": BuildSettingsPage(); break;
        }
    }

    private static Border Card(string title, string description, params UIElement[] children)
        => Card(title, description, false, children);
    private static Border Card(string title, string description, bool highlighted, params UIElement[] children)
    {
        string background = highlighted ? "OptionalActionCardBackgroundBrush" : "CardBackgroundFillColorDefaultBrush";
        string stroke = highlighted ? "OptionalActionCardBorderBrush" : "CardStrokeColorDefaultBrush";
        var card = (Border)XamlReader.Load($"<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{{ThemeResource {background}}}' BorderBrush='{{ThemeResource {stroke}}}' BorderThickness='1' CornerRadius='10' Padding='16'/>");
        var content = new StackPanel { Spacing = 12 };
        if (title.Length > 0)
        {
            var heading = new Grid { ColumnSpacing = 12 };
            heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            heading.Children.Add(IconTile(title));
            var titleText = new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(titleText, 1); heading.Children.Add(titleText);
            content.Children.Add(heading);
        }
        if (description.Length > 0) { var help = Paragraph(description); help.Opacity = .75; content.Children.Add(help); }
        foreach (var child in children) content.Children.Add(child); card.Child = content; return card;
    }
    private void AddCard(string title, string description, params UIElement[] children) => body.Children.Add(Card(title, description, children));
    private static Grid TwoColumns(FrameworkElement left, FrameworkElement right)
        => left is Button && right is Button ? ActionButtons(left, right) : Columns(left, right, 720);
    private static Grid ActionButtons(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        left.HorizontalAlignment = right.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(left); grid.Children.Add(right);
        void Arrange()
        {
            bool paired = left.Visibility == Visibility.Visible && right.Visibility == Visibility.Visible;
            bool compact = paired && grid.ActualWidth < 560;
            Grid.SetColumn(right, paired && !compact ? 1 : 0); Grid.SetRow(right, compact ? 1 : 0);
            grid.ColumnSpacing = paired && !compact ? 12 : 0; grid.RowSpacing = compact ? 10 : 0;
        }
        grid.SizeChanged += (_, _) => Arrange();
        left.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Arrange());
        right.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Arrange());
        Arrange();
        return grid;
    }
    private static Grid FormColumns(FrameworkElement left, FrameworkElement right)
        => Columns(left, right, 440);
    private static Grid Columns(FrameworkElement left, FrameworkElement right, double minimumWidth)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(left); grid.Children.Add(right); Grid.SetColumn(right, 1);
        grid.SizeChanged += (_, e) => { bool compact = e.NewSize.Width < minimumWidth; Grid.SetColumn(right, compact ? 0 : 1); Grid.SetRow(right, compact ? 1 : 0); Grid.SetColumnSpan(left, compact ? 2 : 1); Grid.SetColumnSpan(right, compact ? 2 : 1); };
        return grid;
    }
    private Grid ActionRow(string title, string description, string label, Func<Task> action)
    {
        var copy = new StackPanel { Spacing = 4 }; copy.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var help = Paragraph(description); help.Opacity = .7; copy.Children.Add(help);
        var button = Button(label, action); button.VerticalAlignment = VerticalAlignment.Center; button.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(button, title + ": " + label);
        AutomationProperties.SetHelpText(button, description);
        Help(button, description);
        return TwoColumns(copy, button);
    }
    private Button Primary(string label, Func<Task> action, string? description = null)
    {
        var button = Button(label, action, description); button.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; return button;
    }
    private MenuFlyoutItem MenuAction(string label, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = label, Icon = OutlineIcon(label) };
        Help(item, HelpText(label));
        item.Click += async (_, _) => await RunAsync(action, label); return item;
    }
    private DropDownButton More(string label, params (string Label, Func<Task> Action)[] actions)
    {
        var menu = new MenuFlyout();
        foreach (var action in actions)
        {
            if (menu.Items.Count > 0 && action.Label.StartsWith("Удалить", StringComparison.Ordinal)) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuAction(action.Label, action.Action));
        }
        var button = new DropDownButton { Content = label, Flyout = menu };
        Help(button, HelpText(label)); return button;
    }
    private static Expander Details(string title, params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 8, 0, 0) }; foreach (var child in children) panel.Children.Add(child);
        var expander = new Expander { Header = title, Content = panel, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        expander.Expanding += (_, _) => BringExpandedSectionIntoView(expander);
        Help(expander, HelpText(title.Split(" · ", 2)[0])); return expander;
    }
    private bool HasSharingProgress => uiServiceAvailable && ConnectionPresentation.PreparingSharing(snapshot);

    private string SharingProgressCaption => stoppingConnection ? "Останавливаем раздачу VPN…" :
        VpnSharingPolicy.Progress(snapshot?.Sharing);

    private void ShowOperationProgress(bool show)
    {
        bool namedOperation = busy && !connectionRequestInFlight && currentOperation.Length > 0;
        bool sharingOperation = HasSharingProgress && !exitPending && deploymentProgress == null && !namedOperation;

        string caption = deploymentProgress is { } deployment ? deployment.Message : exitPending ? "Останавливаем подключение…" :
            sharingOperation ? SharingProgressCaption :
            stoppingConnection ? "Останавливаем подключение…" :
            namedOperation ? currentOperation.TrimEnd('…', '.') + "…" :
            connectionRequestInFlight ? "Подключаемся…" :
            ConnectionPresentation.InProgress(snapshot?.State) ? ConnectionPresentation.Summary(snapshot) : "";
        operationCaption.Text = caption;
        operationCaption.Visibility = show && caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool indeterminate = show && deploymentProgress == null;
        if (operationProgress.IsIndeterminate != indeterminate) operationProgress.IsIndeterminate = indeterminate;
        if (show && deploymentProgress is { } stage) { operationProgress.Minimum = 0; operationProgress.Maximum = 100; operationProgress.Value = stage.Percent; }
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (operationProgress.Visibility != visibility) operationProgress.Visibility = visibility;
    }
    private void SetBusyVisual(bool value)
    {
        ShowOperationProgress(!WaitingForUserInput && (value || stoppingConnection || ConnectionPresentation.InProgress(snapshot?.State) || HasSharingProgress));
        contentScroll.IsEnabled = !value;
    }
}

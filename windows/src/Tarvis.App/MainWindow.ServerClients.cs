using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;
using System.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace Tarvis.App;

[Microsoft.UI.Xaml.Data.Bindable]
public sealed class ServerClientRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly AdminClientInfo connection = new();
    public ServerClientRow() { }
    public ServerClientRow(AdminClientInfo source) { connection = source; }
    private string CurrentConnectionState => connection.ConnectionStateAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public string ConnectionGlyph => CurrentConnectionState switch { "online" => "●", "offline" => "○", _ => "—" };
    public Brush ConnectionBrush => new SolidColorBrush(CurrentConnectionState == "online" ? Microsoft.UI.Colors.ForestGreen : Microsoft.UI.Colors.Gray);
    public string ConnectionDescription => connection.DescribeConnection(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public void RefreshConnection()
    {
        foreach (string property in new[] { nameof(ConnectionGlyph), nameof(ConnectionBrush), nameof(ConnectionDescription) })
            PropertyChanged?.Invoke(this, new(property));
    }
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public string Access { get; set; } = "";
    public string Device { get; set; } = "";
    public string Download { get; set; } = "";
    public string Upload { get; set; } = "";
    public string Ports { get; set; } = "";
    public string Limits { get; set; } = "";
    public Visibility LimitsVisibility => Limits.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
}

internal sealed partial class MainWindow
{
    private readonly TextBlock serverClientCount = Paragraph("");
    private bool presenceWindowActive = true, presenceInFlight, presenceBlocked;
    private AdminReply? presenceReply;
    private DateTimeOffset nextPresenceCheck;
    private int presenceFailures;
    private CancellationTokenSource? presenceCancellation;
    private readonly ComboBox serverClientFilter = new() { Header = "Показать", ItemsSource = new[] { "Всех клиентов", "Активных", "Отключённых", "С истёкшим сроком", "Без устройства" }, SelectedIndex = 0 };
    private void ConfigureClientList()
    {
        ConfigureTableList(serverClients);
        serverClients.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}" BorderThickness="0,0,0,1" Padding="12,12">
                <Grid ColumnSpacing="16" RowSpacing="8">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="190"/><ColumnDefinition Width="145"/><ColumnDefinition Width="155"/></Grid.ColumnDefinitions>
                  <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                  <StackPanel Spacing="6">
                    <TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" ToolTipService.ToolTip="{Binding Title}"/>
                    <StackPanel Orientation="Horizontal" Spacing="8" ToolTipService.ToolTip="{Binding ConnectionDescription}">
                      <TextBlock Text="{Binding ConnectionGlyph}" Foreground="{Binding ConnectionBrush}" FontSize="18" VerticalAlignment="Center" ToolTipService.ToolTip="{Binding ConnectionDescription}" AutomationProperties.Name="{Binding ConnectionDescription}"/>
                      <Border Background="{ThemeResource ControlFillColorSecondaryBrush}" CornerRadius="6" Padding="8,3" HorizontalAlignment="Left"><TextBlock Text="{Binding Status}" FontSize="12"/></Border>
                    </StackPanel>
                  </StackPanel>
                  <StackPanel Grid.Column="1" Spacing="5">
                    <TextBlock Text="{Binding Access}" TextWrapping="Wrap"/>
                    <TextBlock Text="{Binding Device}" TextWrapping="Wrap" FontSize="12" Opacity="0.75"/>
                  </StackPanel>
                  <StackPanel Grid.Column="2" Spacing="5" HorizontalAlignment="Left">
                    <TextBlock Text="{Binding Download}"/>
                    <TextBlock Text="{Binding Upload}"/>
                  </StackPanel>
                  <TextBlock Grid.Column="3" Text="{Binding Ports}" TextWrapping="Wrap" VerticalAlignment="Center"/>
                  <TextBlock Grid.Row="1" Grid.ColumnSpan="4" Text="{Binding Limits}" Visibility="{Binding LimitsVisibility}" TextWrapping="Wrap" FontSize="12" Opacity="0.75"/>
                </Grid>
              </Border>
            </DataTemplate>
            """);
        serverClients.SelectionChanged += (_, _) => RefreshUiState();
        var presenceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        presenceTimer.Tick += async (_, _) => {
            if (serverClients.ItemsSource is IEnumerable<ServerClientRow> rows)
                foreach (var row in rows) row.RefreshConnection();
            await RefreshClientPresenceAsync();
        };
        presenceTimer.Start();
        Closed += (_, _) => { presenceTimer.Stop(); presenceCancellation?.Cancel(); };
        Activated += (_, args) => {
            presenceWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
            if (!presenceWindowActive) presenceCancellation?.Cancel();
        };
        serverClientFilter.SelectionChanged += (_, _) => FilterServerClients();
        serverClients.DoubleTapped += async (_, _) => { if (serverClients.SelectedIndex >= 0) await RunAsync(() => ClientActionAsync("details"), "Сведения о клиенте"); };
    }
    private async Task RefreshClientPresenceAsync()
    {
        if (closing || !presenceWindowActive || currentSection != "Клиенты сервера" || busy ||
            serverCancellation != null || presenceInFlight || serverReply?.ClientPresenceSupported != true)
        { if (!presenceWindowActive || currentSection != "Клиенты сервера" || busy) presenceCancellation?.Cancel(); return; }
        var source = serverReply!;
        if (!ReferenceEquals(presenceReply, source)) {
            presenceReply = source; presenceBlocked = false; presenceFailures = 0;
            nextPresenceCheck = DateTimeOffset.UtcNow.AddSeconds(30);
        }
        if (presenceBlocked || DateTimeOffset.UtcNow < nextPresenceCheck) return;
        presenceInFlight = true;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        presenceCancellation = cancel;
        int slot = profiles.SelectedSlot;
        long revision = profiles.StorageRevision;
        try {
            var target = ServerTarget();
            var result = await admin.RunAsync(target, AdminOperation.Presence(), cancel.Token);
            if (closing || cancel.IsCancellationRequested || !presenceWindowActive || busy ||
                currentSection != "Клиенты сервера" || slot != profiles.SelectedSlot || revision != profiles.StorageRevision ||
                !ReferenceEquals(source, serverReply) || !ReferenceEquals(target, profiles.Profiles[slot].Server)) return;
            var updates = result.Presence.ToDictionary(p => p.Password, StringComparer.Ordinal);
            foreach (var client in source.Clients)
                client.ApplyPresence(updates.GetValueOrDefault(client.Password));
            if (serverClients.ItemsSource is IEnumerable<ServerClientRow> rows)
                foreach (var row in rows) row.RefreshConnection();
            presenceFailures = 0;
            nextPresenceCheck = DateTimeOffset.UtcNow.AddSeconds(30);
        }
        catch (OperationCanceledException) { nextPresenceCheck = DateTimeOffset.UtcNow.AddSeconds(30); }
        catch (AdminException error) when (error.Code is "host_key" or "host_key_unavailable" or "authentication" or
            "private_key" or "main_password" or "sudo" or "authentication_timeout" or "ssh_protocol") { presenceBlocked = true; }
        catch (AdminException error) when (error.Code == "rejected") { presenceBlocked = true; }
        catch (Exception error) when (error is InvalidDataException or ProfileEditException) { presenceBlocked = true; }
        catch (Exception) {
            presenceFailures = Math.Min(4, presenceFailures + 1);
            nextPresenceCheck = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, 30 * (1 << presenceFailures)));
        }
        finally { presenceCancellation = null; presenceInFlight = false; }
    }
    private FrameworkElement ClientTableView() => TableView(serverClients, 820, ("Клиент", -1), ("Доступ", 190), ("Трафик", 145), ("Порты", 155));
    private MenuFlyout ClientActionsMenu(bool includeDetails)
    {
        var menu = new MenuFlyout();
        if (includeDetails) menu.Items.Add(MenuAction("Сведения о клиенте", () => ClientActionAsync("details")));
        menu.Items.Add(MenuAction("История устройств и трафик", ShowClientHistoryAsync));
        menu.Items.Add(new MenuFlyoutSeparator());
        MenuFlyoutSubItem Group(string title, params (string Label, Func<Task> Action)[] actions)
        {
            var group = new MenuFlyoutSubItem { Text = title, Icon = OutlineIcon(title) };
            foreach (var action in actions) group.Items.Add(MenuAction(action.Label, action.Action));
            menu.Items.Add(group); return group;
        }
        var parameters = Group("Параметры", ("Переименовать", () => ClientActionAsync("set-label")),
            ("Изменить срок", () => ClientActionAsync("set-expiry")), ("Квота и скорость", EditClientLimitsAsync),
            ("Изменить порты", () => ClientActionAsync("set-ports")), ("Изменить VK-хеши", () => ClientActionAsync("set-hash")),
            ("Изменить пароль", () => ClientActionAsync("set-password")));
        var access = Group("Доступ", ("Активировать", () => ClientActionAsync("activate")),
            ("Деактивировать", () => ClientActionAsync("deactivate")), ("Отвязать устройство", () => ClientActionAsync("unbind")));
        Group("Перенос", ("Экспортировать клиента в .wdtt", ExportServerClientAsync),
            ("Экспортировать статистику и историю", ExportClientStateAsync), ("Импортировать статистику и историю", ImportClientStateAsync));
        menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(MenuAction("Удалить клиента", () => ClientActionAsync("delete")));
        var rowActions = menu.Items.Where(x => x is not MenuFlyoutSeparator).ToArray();
        var rowParts = menu.Items.ToArray();
        MenuFlyoutItem[] tableActions = includeDetails ? [MenuAction("Обновить список", RefreshServerAsync), MenuAction("Создать клиента", CreateServerClientAsync)] : [];
        var tableSeparator = new MenuFlyoutSeparator();
        if (tableActions.Length > 0) { menu.Items.Add(tableSeparator); foreach (var action in tableActions) menu.Items.Add(action); }
        menu.Opening += (_, _) =>
        {
            bool selected = serverReply != null && serverClients.SelectedIndex >= 0 && serverClients.SelectedIndex < visibleClientIndices.Length;
            foreach (var part in rowParts) part.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            tableSeparator.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            foreach (var item in rowActions) item.IsEnabled = selected && !busy;
            foreach (var item in tableActions) item.IsEnabled = !busy;
            if (!selected) return;
            var client = SelectedServerClient();
            parameters.Items[2].IsEnabled = client.LimitsSupported;
            access.Items[0].IsEnabled = client.Status == "deactivated";
            access.Items[1].IsEnabled = client.Status == "active";
            access.Items[2].IsEnabled = client.Bound;
        };
        return menu;
    }
    private async Task ShowClientInformationAsync(AdminReply reply, ServerAccess target)
    {
        var client = reply.Client!;
        var clean = new Redactor([target.Password, target.MainPassword, target.PrivateKey, target.Passphrase, client.Password, .. client.Hashes.Split(',')]);
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(ClientOverview(client, clean, ports: true));
        var password = new SecretBox { Header = "Пароль клиента", IsReadOnly = true, Password = client.Password };
        var hashes = new SecretBox { Header = "VK-хеши", IsReadOnly = true, Multiline = true, Password = client.Hashes };
        panel.Children.Add(Details("Данные подключения", password, hashes, Paragraph("Пароль и хеши можно выделить и скопировать. Передавайте их только получателю.")));
        panel.Children.Add(InformationHeading("Трафик")); panel.Children.Add(TrafficView(client.Traffic));
        if (client.LimitsSupported) panel.Children.Add(Details("Квота и скорость", ClientLimitsInformation(client.Limits)));
        panel.Children.Add(Details("Сведения об устройстве", InformationView(reply.DescribeDevice(client, target))));
        panel.Children.Add(Details($"История привязок · {client.History.Count}", ClientHistoryEntries(client, clean)));
        var copy = new Button { Content = "Скопировать ссылку подключения" };
        var feedback = Paragraph("");
        string publicHost = reply.EffectivePublicHost.Length > 0 ? reply.EffectivePublicHost : reply.PublicHost;
        string Link()
        {
            try { return client.ConnectionLink(publicHost, target.Host, clean.Clean(client.Title)); }
            catch (Exception error) when (error is FormatException or ArgumentException)
            { throw new ProfileEditException("Не удалось создать ссылку клиента. Проверьте публичный адрес сервера, порты и сохранённые VK-хеши."); }
        }
        copy.Click += (_, _) => { try { CopySensitive(Link(), feedback); } catch (ProfileEditException error) { feedback.Text = error.Message; } };
        panel.Children.Add(copy); panel.Children.Add(feedback);
        var dialog = ClientDialog("Сведения о клиенте", panel, "Показать QR");
        dialog.CloseButtonText = "Закрыть";
        try { if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ShowConnectionQrAsync(Link()); }
        finally { password.Password = hashes.Password = ""; }
    }
    private static (StackPanel Panel, TextBox Quota, TextBox Down, TextBox Up, ComboBox Mode, TextBox QuotaDown, TextBox QuotaUp) LimitsFields(ClientLimits value, bool directionalSupported = false)
    {
        var quota = new TextBox { Header = "Квота трафика · ГБ", Text = ClientAdministration.Amount(value.QuotaBytes, 1_000_000_000), MaxLength = 24 };
        var down = new TextBox { Header = "Скачивание · Мбит/с", Text = ClientAdministration.Amount(value.DownloadKbps, 1000), MaxLength = 24 };
        var up = new TextBox { Header = "Отправка · Мбит/с", Text = ClientAdministration.Amount(value.UploadKbps, 1000), MaxLength = 24 };
        var panel = new StackPanel { Spacing = 12 };
        var quotaHint = Paragraph("");
        var directionHint = Paragraph("Приём — на устройство, отдача — с устройства. При исчерпании одного направления TCP может перестать работать в обоих.");
        panel.Children.Add(Paragraph("0 — без ограничения. 1 ГБ квоты = 1 000 000 000 байт."));
        var mode=new ComboBox { Header="Режим квоты", ItemsSource=new[]{"Общая: приём + отдача","Раздельно"}, SelectedIndex=value.Split ? 1 : 0, IsEnabled=directionalSupported };
        var quotaDown=new TextBox { Header="Квота приёма · ГБ",Text=ClientAdministration.Amount(value.DownloadQuotaBytes,1_000_000_000),MaxLength=24 };
        var quotaUp=new TextBox { Header="Квота отдачи · ГБ",Text=ClientAdministration.Amount(value.UploadQuotaBytes,1_000_000_000),MaxLength=24 };
        void Visibility()
        {
            bool split = mode.SelectedIndex == 1;
            quota.Visibility = split ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
            quotaDown.Visibility = quotaUp.Visibility = split ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
            quotaHint.Text = split ? "У каждого направления свой объём. Ноль в одном из полей оставляет это направление без ограничения." : "Общий объём расходуется на приём и отдачу вместе.";
            directionHint.Visibility = split ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        mode.SelectionChanged+=(_,_)=>Visibility(); Visibility();
        panel.Children.Add(mode); panel.Children.Add(quotaHint); panel.Children.Add(quota); panel.Children.Add(quotaDown);panel.Children.Add(quotaUp);panel.Children.Add(FormColumns(down,up));
        panel.Children.Add(directionHint);
        if (!directionalSupported) panel.Children.Add(Paragraph("Для раздельных квот обновите сервер."));
        return (panel, quota, down, up, mode, quotaDown, quotaUp);
    }
    private async Task EditClientLimitsAsync()
    {
        var target = ServerTarget(); var selected = SelectedServerClient();
        var reply = await ServerCallAsync(target, AdminOperation.Client("details", selected.Password)); var client = reply.Client!;
        if (!client.LimitsSupported) throw new ProfileEditException("Эта версия сервера не поддерживает квоту и скорость. Обновите сервер с сохранением данных.");
        var fields = LimitsFields(client.Limits, client.Limits.Version >= 2);
        fields.Panel.Children.Insert(0, ClientIdentity(client, ClientRedactor(client, target)));
        fields.Panel.Children.Insert(1, ClientQuotaUsage(client.Limits));
        var reset = new CheckBox { Content = Paragraph("Начать отсчёт квоты заново") };
        fields.Panel.Children.Add(reset); fields.Panel.Children.Add(Paragraph("Обычная статистика трафика и история сохраняются. Без этой отметки расход квоты также сохраняется."));
        if (client.LimitEvents.Count > 0) { var events = new StackPanel { Spacing = 10 }; foreach (string entry in client.LimitEvents) events.Children.Add(Selectable(entry)); fields.Panel.Children.Add(Details("История изменений", events)); }
        var dialog = ClientDialog("Квота и скорость", fields.Panel, "Сохранить"); AdminOperation? operation = null;
        ValidateForm(dialog, () => operation = AdminOperation.SetClientLimits(client, ClientAdministration.ParseLimits(fields.Quota.Text, fields.Down.Text, fields.Up.Text, fields.Mode.SelectedIndex == 1, fields.QuotaDown.Text, fields.QuotaUp.Text, client.Limits), reset.IsChecked == true));
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (reset.IsChecked == true && !await ConfirmAsync("Сбросить расход квоты?", "Клиент снова сможет использовать весь объём квоты. Статистика трафика за периоды останется прежней.", "Сохранить и сбросить")) return;
        await AfterServerMutationAsync(await ServerCallAsync(target, operation!), target);
    }
    private async Task CreateDetailedClientAsync()
    {
        var target = ServerTarget(); var state = await ServerCallAsync(target, AdminOperation.List());
        var label = new TextBox { Header = "Название клиента", MaxLength = 40 };
        var days = new NumberBox { Header = "Срок · дней (0 — бессрочно)", Value = 30, Minimum = 0, Maximum = 365 };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (int value in new[] { 7, 30, 90, 365, 0 }) { var button = new Button { Content = value == 0 ? "Без срока" : value.ToString() }; button.Click += (_, _) => days.Value = value; presets.Children.Add(button); }
        var hashes = new SecretBox { Header = "VK-хеши или ссылки звонков · до четырёх", Multiline = true, MaxLength = 4096 };
        var ports = new TextBox { Header = "Свои порты · DTLS, WG, локальный", PlaceholderText = state.DefaultPorts, MaxLength = 32 };
        var password = new SecretBox { Header = "Свой пароль · 16 символов", MaxLength = 16 };
        var generate = new Button { Content = "Сгенерировать пароль" }; generate.Click += (_, _) => password.Password = ClientAdministration.GeneratePassword();
        var limits = LimitsFields(new(),state.DirectionalLimitsSupported);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(label); panel.Children.Add(days); panel.Children.Add(presets);
        panel.Children.Add(Details("VK-хеши", hashes, Paragraph("В режиме «Без аккаунта» аккаунт ВК и ВК-хеши не нужны: поле можно оставить пустым. Для других режимов хеши можно добавить позже. Хеши владельца автоматически не копируются.")));
        panel.Children.Add(Details("Порты и пароль", ports, Paragraph("Пустое поле портов — настройки сервера. Пустой пароль — сервер создаст случайный пароль."), password, generate));
        if (state.ClientLimitsSupported) panel.Children.Add(Details("Квота и скорость", limits.Panel));
        var dialog = ClientDialog("Новый клиент", panel, "Создать"); AdminOperation? operation = null;
        ValidateForm(dialog, () => {
            if (!double.IsFinite(days.Value) || days.Value != Math.Truncate(days.Value) || days.Value is < 0 or > 365) throw new ProfileEditException("Укажите целое число дней от 0 до 365.");
            if (password.Password.Length > 0) ClientAdministration.ValidatePassword(password.Password, target.MainPassword, state.Clients.Select(c => c.Password));
            try { operation = AdminOperation.Create(label.Text.Trim(), (int)days.Value, ports.Text.Trim(), hashes.Password, password.Password,
                state.ClientLimitsSupported ? ClientAdministration.ParseLimits(limits.Quota.Text, limits.Down.Text, limits.Up.Text, limits.Mode.SelectedIndex == 1, limits.QuotaDown.Text, limits.QuotaUp.Text) : new(), state.ClientLimitsSupported); }
            catch (ArgumentException) { throw new ProfileEditException("Проверьте название, до четырёх VK-хешей и три порта от 1 до 65535 через запятую."); }
        });
        try { if (await dialog.ShowAsync() == ContentDialogResult.Primary) await AfterServerMutationAsync(await ServerCallAsync(target, operation!), target); }
        finally { password.Password = hashes.Password = ""; }
    }
}

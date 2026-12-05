using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ToggleSwitch vpnSharingToggle = new() { Header = "Раздавать VPN другим устройствам", OnContent = "Включено", OffContent = "Выключено" };
    private readonly ToggleSwitch mobileHostVpn = new() { Header = "Использовать VPN также на этом компьютере", OnContent = "Включено", OffContent = "Выключено" };
    private readonly ComboBox vpnSharingNetwork = new() { Header = "Раздавать через", PlaceholderText = "Мобильный хот-спот Windows или отдельная локальная сеть", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar vpnSharingProgress = new() { IsIndeterminate = true, Height = 3, Visibility = Visibility.Collapsed };
    private readonly TextBlock vpnSharingHint = Paragraph("");
    private FrameworkElement? vpnSharingSettings, vpnSharingFields, vpnSharingStatus;
    private string vpnSharingInterfaceId = "";
    private bool vpnSharingMobileSelection;
    private bool updatingVpnSharingNetworks;
    private long vpnSharingChoiceRevision;
    private readonly TextBlock vpnSharingState = Paragraph(""), vpnSharingStateHint = Paragraph("");
    private readonly TextBlock vpnSharingPowerState = Paragraph(""), sharingPowerNote = Paragraph("");
    private Button? profileWifiDetails, profileHotspotSettings, sharingWifiDetails, sharingPowerSettings;
    private Button? retrySharingButton, restoreSharingButton, forgetSharingButton;
    private FrameworkElement? sharingNetworkActions, sharingMainActions;
    private Expander? sharingDiagnostics;

    private FrameworkElement VpnSharingSettingsView()
    {
        vpnSharingToggle.Toggled += async (_, _) =>
        {
            RefreshVpnSharingSettings(); ProfileFieldsChanged();
            if (loading) return;
            if (!vpnSharingToggle.IsOn)
            {
                mobileHotspot.RequestStop(profiles.SelectedSlot);
                await RunAsync(async () => { await PrepareHotspotPowerAsync(false); await StopCreatedHotspotAsync(); }, "Остановить раздачу VPN"); return;
            }
            mobileHotspot.KeepRunning(profiles.SelectedSlot);
            if (vpnSharingInterfaceId.Length == 0) vpnSharingInterfaceId = VpnSharingPolicy.MobileHotspot;
            RefreshVpnSharingNetworks(); ProfileFieldsChanged();
        };
        vpnSharingNetwork.SelectionChanged += (_, _) =>
        {
            if (updatingVpnSharingNetworks) return;
            if (vpnSharingNetwork.SelectedItem is ComboBoxItem { Tag: ProxyNetworkChoice item })
            { vpnSharingInterfaceId = item.Id; vpnSharingMobileSelection = MobileVpnSharing.IsWifiDirect(item.Id); vpnSharingChoiceRevision++; }
            RefreshVpnSharingHint(); ProfileFieldsChanged();
        };
        vpnSharingNetwork.DropDownClosed += (_, _) => RefreshVpnSharingNetworks();
        mobileHostVpn.Toggled += (_, _) => ProfileFieldsChanged();
        Help(mobileHostVpn, "Устройства хот-спота всегда используют TARVIS. Включите переключатель, чтобы компьютер использовал правила адресов и приложений этого профиля.");
        Help(vpnSharingToggle, "Разрешает раздачу для этого профиля. При подключении VPN служба запустит мобильный хот-спот или перезапустит работающий с источником TARVIS. Остановка профиля выключит эту точку.");
        Help(vpnSharingNetwork, "Для Wi-Fi выберите «Мобильный хот-спот Windows (Wi-Fi)» — включать его вручную не нужно. Можно выбрать конкретный адаптер или отдельную проводную сеть без шлюза. Сохранённый выбор не меняется автоматически.");
        profileWifiDetails = HotspotCredentialsButton();
        profileHotspotSettings = Button("Настроить хот-спот в Windows", OpenHotspotSettingsAsync);
        vpnSharingFields = new StackPanel { Spacing = 12, Children =
        {
            vpnSharingNetwork, mobileHostVpn, vpnSharingHint,
            profileWifiDetails,
            TwoColumns(Button("Обновить сети", async () => { if (!await LoadNetworkCandidatesAsync()) throw new ProfileEditException("Служба не предоставила список сетей. Повторите обновление."); }), profileHotspotSettings),
            Details("Как подключить устройства", Paragraph("Для Wi-Fi выберите мобильный хот-спот Windows и подключите профиль. Имя сети и пароль доступны в приложении. На телефоне выберите автоматическое получение IP и DNS."),
                Paragraph("Для проводной раздачи выберите отдельный адаптер без шлюза, полный IPv4 и режим без разделения по приложениям. Защита проводной сети управляется в разделе «Подключение»."))
        } };
        return Card("Раздача VPN", "Интернет для устройств через VPN компьютера — без прокси на телефоне.", vpnSharingToggle, vpnSharingFields);
    }
    private void RefreshVpnSharingSettings()
    {
        if (vpnSharingSettings != null) vpnSharingSettings.Visibility = mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (vpnSharingFields != null) vpnSharingFields.Visibility = vpnSharingToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
    }
    private void RefreshVpnSharingNetworks()
    {
        updatingVpnSharingNetworks = true;
        try
        {
            // Windows can remove the Wi-Fi Direct adapter while the hotspot is
            // Off. Keep its saved type and exact user choice across that gap.
            vpnSharingMobileSelection |= MobileVpnSharing.IsWifiDirect(vpnSharingInterfaceId);
            var networks = CurrentNetworks().Where(value => !value.HasGateway && value.Kind != "upstream" || value.InterfaceId == vpnSharingInterfaceId).ToArray();
            var choices = networks.Select(value => new ProxyNetworkChoice(value.InterfaceId, ProxyNetworkPresentation.Label(value), ProxyNetworkPresentation.SharingDestination(value))).ToList();
            choices.Insert(0, new(VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows (Wi-Fi)", true));
            if (vpnSharingToggle.IsOn && vpnSharingInterfaceId.Length == 0) vpnSharingInterfaceId = VpnSharingPolicy.MobileHotspot;
            if (vpnSharingInterfaceId.Length > 0 && choices.All(value => value.Id != vpnSharingInterfaceId)) choices.Add(new(vpnSharingInterfaceId,
                vpnSharingMobileSelection ? "Сохранённый адаптер хот-спота · сейчас недоступен" : "Сохранённая сеть недоступна для раздачи", false));
            if (vpnSharingNetwork.ItemsSource is not ComboBoxItem[] previous || !previous.Select(value => (ProxyNetworkChoice)value.Tag).SequenceEqual(choices))
                vpnSharingNetwork.ItemsSource = choices.Select(value => new ComboBoxItem { Content = value.Label, Tag = value, IsEnabled = value.Available }).ToArray();
            vpnSharingNetwork.SelectedItem = ((ComboBoxItem[])vpnSharingNetwork.ItemsSource).FirstOrDefault(value => ((ProxyNetworkChoice)value.Tag).Id == vpnSharingInterfaceId);
            RefreshVpnSharingHint();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { vpnSharingHint.Text = "Windows не предоставила список сетей. Повторите обновление."; }
        finally { updatingVpnSharingNetworks = false; }
    }
    private void RefreshVpnSharingHint()
    {
        bool mobile = vpnSharingInterfaceId == VpnSharingPolicy.MobileHotspot || vpnSharingMobileSelection;
        var mobileVisibility = mobile ? Visibility.Visible : Visibility.Collapsed;
        mobileHostVpn.Visibility = mobileVisibility;
        if (profileWifiDetails != null) profileWifiDetails.Visibility = mobileVisibility;
        if (profileHotspotSettings != null) profileHotspotSettings.Visibility = mobileVisibility;
        if (mobile)
        {
            vpnSharingHint.Text = "Хот-спот запустится при подключении профиля. Уже работающая точка будет перезапущена с VPN. После «Раздача VPN готова» подключите телефон по Wi-Fi с автоматическими IP и DNS. «Отключить» остановит точку.";
            return;
        }
        var network = CurrentNetwork(vpnSharingInterfaceId);
        vpnSharingHint.Text = network == null ? "Включите хот-спот Windows, затем обновите список. Выберите сеть раздачи, к которой подключён телефон. Источник интернета компьютера для этого не подходит."
            : network.HasGateway || network.Kind == "upstream" ? VpnSharingPolicy.Message("sharing_downstream_required")
            : ProxyNetworkPresentation.UnavailableHint(network) ?? ("Сеть устройств: " + network.AllowedCidr + ". Windows может изменить её адреса при включении раздачи.");
    }
    private Button HotspotCredentialsButton(bool emphasize = false)
    {
        const string label = "QR‑код и пароль Wi‑Fi";
        var button = Button(label, HotspotDetailsAsync, "Показать имя сети, пароль и QR-код. Отсканируйте его камерой телефона или подключитесь по паролю.");
        var icon = (FontIcon)XamlReader.Load("""
            <FontIcon xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Glyph="&#xED14;" FontSize="17"
                Foreground="{ThemeResource SystemFillColorAttentionBrush}" VerticalAlignment="Center"/>
            """);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (emphasize) text.FontWeight = FontWeights.SemiBold;
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(icon);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        button.Content = content;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(button, label);
        return button;
    }

    private void BuildVpnSharingStatus()
    {
        retrySharingButton = Primary("Повторить раздачу", RetryVpnSharingAsync, "Повторить настройку раздачи в действующем VPN, сохранив его сеть. Несохранённые изменения профиля не применяются.");
        restoreSharingButton = Button("Вернуть обычную раздачу", () => ReleaseVpnSharingAsync(false), "Остановить подключение TARVIS, восстановить прежние настройки раздачи Windows и снять защиту от прямого выхода устройств. Следующее подключение с раздачей VPN включит защиту снова.");
        forgetSharingButton = Button("Снять защиту без восстановления", () => ReleaseVpnSharingAsync(true), "Остановить подключение TARVIS и снять блокировку раздачи, оставив текущие настройки Windows. Полезно, если восстановление не удаётся или защита мешает новому подключению. Потребуется подтверждение; устройства смогут выходить вне VPN.");
        sharingWifiDetails = HotspotCredentialsButton(emphasize: true);
        sharingPowerSettings = Button("Настроить хот-спот в Windows", OpenHotspotSettingsAsync, "Открыть настройки хот-спота и энергосбережения.");
        sharingNetworkActions = TwoColumns(Button("Показать сеть раздачи", async () =>
        {
            int slot = snapshot?.Slot ?? profiles.SelectedSlot;
            if (slot is < 0 or > 2) slot = profiles.SelectedSlot;
            if (slot != profiles.SelectedSlot) await SelectSlotAsync(slot);
            if (slot != profiles.SelectedSlot) return;
            NavigateTo("Параметры профиля");
            await LoadNetworkCandidatesAsync();
            if (slot != profiles.SelectedSlot || closing || currentSection != "Параметры профиля") return;
            RefreshVpnSharingNetworks();
            await RevealTargetAsync(vpnSharingNetwork, focus: true);
        }, "Обновить список и показать сохранённую сеть раздачи. Выбор сети не заменяется автоматически."),
            Button("Настройки сети Windows", async () =>
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-status")))
                    throw new ProfileEditException("Откройте «Параметры Windows → Сеть и Интернет», чтобы проверить сетевые подключения.");
            }, "Открыть сетевые параметры Windows для проверки адаптеров, IP-адреса и DNS."));
        sharingMainActions = new StackPanel { Spacing = 8, Children =
        {
            TwoColumns(retrySharingButton, restoreSharingButton), forgetSharingButton
        } };
        sharingDiagnostics = Details("Настройки и диагностика", sharingNetworkActions, sharingPowerSettings, sharingPowerNote);
        vpnSharingState.FontWeight = FontWeights.SemiBold;
        vpnSharingStatus = Card("Раздача VPN", "", vpnSharingState, vpnSharingProgress,
            sharingWifiDetails, vpnSharingStateHint, HotspotClientsView(), vpnSharingPowerState, sharingMainActions, sharingDiagnostics);
        body.Children.Add(vpnSharingStatus); RefreshVpnSharingStatus();
    }
    private void RefreshVpnSharingStatus()
    {
        var sharing = snapshot?.Sharing;
        RefreshHotspotPowerLabels();
        if (vpnSharingStatus == null) return;
        string power = HotspotPowerState();
        bool attention = HotspotPowerPresentation.NeedsAttention(power);
        vpnSharingStatus.Visibility = sharing != null || attention ? Visibility.Visible : Visibility.Collapsed;
        vpnSharingProgress.Visibility = HasSharingProgress ? Visibility.Visible : Visibility.Collapsed;
        bool mobile = sharing?.InterfaceId == VpnSharingPolicy.MobileHotspot;
        bool preparing = sharing?.State == "preparing";
        bool canJoinWifi = ConnectionPresentation.CanShowHotspotCredentials(snapshot);
        bool waitingForTransport = canJoinWifi && ConnectionPresentation.MobileWaitingForTransport(snapshot);
        sharingWifiDetails!.Visibility = canJoinWifi ? Visibility.Visible : Visibility.Collapsed;
        vpnSharingPowerState.Text = attention ? HotspotPowerPresentation.Message(power) : "";
        vpnSharingPowerState.Visibility = attention ? Visibility.Visible : Visibility.Collapsed;
        sharingPowerNote.Text = mobile && !attention && power.Length > 0 ? HotspotPowerPresentation.Message(power) : "";
        sharingPowerNote.Visibility = sharingPowerNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        sharingPowerSettings!.Visibility = mobile || attention ? Visibility.Visible : Visibility.Collapsed;
        sharingNetworkActions!.Visibility = sharing != null && !preparing ? Visibility.Visible : Visibility.Collapsed;
        sharingDiagnostics!.Visibility = sharing != null && !preparing || attention ? Visibility.Visible : Visibility.Collapsed;
        if (sharingDiagnostics.Visibility == Visibility.Collapsed) sharingDiagnostics.IsExpanded = false;
        vpnSharingState.Visibility = sharing != null ? Visibility.Visible : Visibility.Collapsed;
        vpnSharingStateHint.Visibility = Visibility.Collapsed;
        sharingMainActions!.Visibility = sharing != null && !preparing && (!mobile || sharing.State is "paused" or "error")
            ? Visibility.Visible : Visibility.Collapsed;
        if (sharing == null) return;
        vpnSharingState.Text = sharing.State switch
        {
            "ready" when waitingForTransport => "Хот-спот включён · ожидаем канал VPN",
            "ready" => string.Join(" · ", new[] { "Раздача VPN готова", sharing.NetworkName, sharing.Address }.Where(value => value.Length > 0)),
            "preparing" => SharingProgressCaption,
            "error" => "Раздача VPN требует внимания",
            _ => "Раздача приостановлена · выход через эту сеть вне VPN заблокирован"
        };
        vpnSharingStateHint.Text = preparing ? "Подключайте устройства после готовности раздачи."
            : sharing.Code.Length > 0 ? VpnSharingPolicy.Message(sharing.Code)
            : waitingForTransport ? "Телефон уже может подключиться к Wi‑Fi. Интернет появится, когда восстановится канал VPN."
            : sharing.State == "ready" ? mobile ? "" : "Подключите устройства к этой локальной сети."
            : "Подключите профиль с раздачей VPN или верните обычную раздачу Windows.";
        vpnSharingStateHint.Visibility = vpnSharingStateHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        retrySharingButton!.Visibility = !mobile && sharing.State == "error" && snapshot!.State == "vpn_ready" ? Visibility.Visible : Visibility.Collapsed;
        retrySharingButton.IsEnabled = uiServiceAvailable && !busy;
        restoreSharingButton!.IsEnabled = uiServiceAvailable && !busy && !preparing;
        forgetSharingButton!.Visibility = mobile ? Visibility.Collapsed : Visibility.Visible;
        forgetSharingButton.IsEnabled = uiServiceAvailable && !busy;
    }
    private async Task RetryVpnSharingAsync()
    {
        var current = snapshot ?? throw new ProfileEditException(StatusText.Error("runtime_changed"), "runtime_changed");
        var expected = current.Sharing ?? throw new ProfileEditException(StatusText.Error("runtime_changed"), "runtime_changed");
        var response = await client.CallAsync(new() { Operation = "sharing_retry", Sharing = new(expected.LeaseId),
            ExpectedRuntime = new(current.InstanceId, current.Generation) });
        Update(response);
        if (!response.Ok) throw new ProfileEditException(StatusText.Error(response.Code), response.Code);
    }
    private async Task ReleaseVpnSharingAsync(bool keepWindowsSettings)
    {
        var expected = snapshot?.Sharing ?? throw new ProfileEditException("Состояние раздачи изменилось. Обновите страницу.");
        var runtime = new Tarvis.Protocol.RuntimeExpectation(snapshot!.InstanceId, snapshot.Generation);
        string message = keepWindowsSettings
            ? "Подключение TARVIS отключится. Текущие настройки Windows сохранятся, защита раздачи будет снята. Устройства смогут выходить в обычный интернет, если он настроен в Windows."
            : "Подключение TARVIS отключится. Прежние настройки раздачи Windows будут восстановлены. Устройства смогут выходить в обычный интернет без VPN.";
        if (await Dialog(keepWindowsSettings ? "Снять защиту раздачи?" : "Вернуть обычную раздачу?", Paragraph(message), "Продолжить").ShowAsync() != ContentDialogResult.Primary) return;
        var response = await client.CallAsync(new() { Operation = keepWindowsSettings ? "sharing_forget" : "sharing_release", Sharing = new(expected.LeaseId), ExpectedRuntime = runtime });
        Update(response);
        if (!response.Ok && !keepWindowsSettings && response.Code is "sharing_restore_conflict" or "sharing_state_unconfirmed")
        {
            if (snapshot?.Sharing?.LeaseId != expected.LeaseId) throw new ProfileEditException(StatusText.Error("runtime_changed"), "runtime_changed");
            var recoveryRuntime = new Tarvis.Protocol.RuntimeExpectation(snapshot.InstanceId, snapshot.Generation);
            string recoveryMessage = "Безопасно восстановить прежние настройки не удалось. Можно оставить текущие настройки Windows и снять блокировку TARVIS. Устройства смогут пользоваться обычным интернетом, если раздача настроена в Windows. При необходимости включите хот-спот в параметрах Windows.";
            if (await Dialog("Как вернуть обычную раздачу?", Paragraph(recoveryMessage), "Снять защиту").ShowAsync() != ContentDialogResult.Primary) return;
            response = await client.CallAsync(new() { Operation = "sharing_forget", Sharing = new(expected.LeaseId), ExpectedRuntime = recoveryRuntime });
            Update(response);
        }
        if (!response.Ok) throw new ProfileEditException(StatusText.Error(response.Code), response.Code);
    }
}

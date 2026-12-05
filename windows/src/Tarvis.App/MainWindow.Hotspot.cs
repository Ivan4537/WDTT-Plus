using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private bool hotspotStarting;
    private readonly MobileHotspot mobileHotspot = new();
    private readonly List<TextBlock> hotspotStateLabels = [];
    private readonly List<TextBlock> hotspotPowerLabels = [];
    private readonly List<Button> hotspotStartButtons = [];
    private bool readingHotspot;
    private string hotspotManualHint = "";
    private string hotspotNotice = "", hotspotState = "Unknown";
    private int hotspotPreparationSlot = -1;
    private long hotspotPreparationRenewAt;
    private bool updatingHotspotPower;
    private async Task PrepareHotspotPowerAsync(bool prepare)
    {
        if (updatingHotspotPower) return;
        updatingHotspotPower = true;
        try
        {
            var current = snapshot;
            if (current == null) return;
            var reply = await client.CallAsync(new() { Operation = prepare ? "hotspot_power_prepare" : "hotspot_power_release",
                ExpectedRuntime = new(current.InstanceId, current.Generation) });
            if (reply.Ok)
            {
                hotspotPreparationSlot = prepare ? profiles.SelectedSlot : -1;
                hotspotPreparationRenewAt = Environment.TickCount64 + 25000;
                if (!closing && !exitPending) Update(reply);
            }
        }
        // Power saving is optional. Its failure must not block starting Wi-Fi
        // or replace a more useful transport error with an IPC warning.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException) { }
        finally { updatingHotspotPower = false; }
    }
    private async Task MaintainHotspotPowerAsync()
    {
        if (hotspotPreparationSlot < 0 || updatingHotspotPower || hotspotStarting || busy) return;
        if (hotspotPreparationSlot != profiles.SelectedSlot || mode.SelectedIndex != 0 || !vpnSharingToggle.IsOn || hotspotState == "Off")
        { await PrepareHotspotPowerAsync(false); return; }
        if (Environment.TickCount64 >= hotspotPreparationRenewAt)
        {
            hotspotPreparationRenewAt = Environment.TickCount64 + 25000;
            await PrepareHotspotPowerAsync(true);
        }
    }

    private FrameworkElement HotspotControls(bool forVpn)
    {
        var state = Paragraph("Проверяем состояние хот-спота…");
        hotspotStateLabels.Add(state);
        var start = Button("Включить хот-спот", () => StartHotspotAsync(forVpn), "Включить мобильный хот-спот с настройками Windows. Уже работающий хот-спот не перезапускается. Выбранная сеть раздачи сохраняется.");
        hotspotStartButtons.Add(start);
        var controls = new StackPanel { Spacing = 8, Children = { state, TwoColumns(
            start,
            Button("Имя, пароль и QR Wi-Fi", HotspotDetailsAsync, "Показать имя, пароль и QR-код для подключения к мобильному хот-споту Windows. Это данные Wi-Fi, а не пароль прокси или VPN.")) } };
        if (forVpn)
        {
            var power = Paragraph(HotspotPowerPresentation.Message(""));
            hotspotPowerLabels.Add(power); controls.Children.Add(power);
        }
        return controls;
    }

    private void RefreshHotspotButtons()
    {
        foreach (var button in hotspotStartButtons)
        {
            button.Content = hotspotState == "On" ? "Хот-спот включён" : hotspotStarting || hotspotState == "InTransition" ? "Изменение состояния…" : "Включить хот-спот";
            button.IsEnabled = !busy && !closing && !exitPending && !hotspotStarting && hotspotState is not ("On" or "InTransition");
        }
    }

    private string HotspotPowerState() => snapshot?.Logs.LastOrDefault(value => value.Code.StartsWith("hotspot_power_", StringComparison.Ordinal))?.Code[14..] ?? "";
    private void RefreshHotspotPowerLabels()
    {
        foreach (var label in hotspotPowerLabels) label.Text = HotspotPowerPresentation.Message(HotspotPowerState());
    }

    private async Task RefreshHotspotStateAsync()
    {
        if (readingHotspot || hotspotStarting || closing || exitPending) return;
        readingHotspot = true;
        string text;
        try
        {
            var info = await mobileHotspot.ReadAsync();
            hotspotState = info.State;
            if (info.State == "On")
            {
                hotspotManualHint = "";
                // Clear only this action's obsolete warning, never a newer
                // connection/SSH/error notification from a different action.
                if (hotspotNotice.Length > 0 && notice.Text == hotspotNotice) notice.Text = "";
                hotspotNotice = "";
            }
            text = info.State switch
            {
                "On" when mobileHotspot.StopRequested => "Хот-спот включён · выключится после отключения VPN",
                "On" when mobileHotspot.OwnsHotspot => "Хот-спот включён · запущен TARVIS",
                "On" => "Хот-спот включён · управляется Windows",
                "Off" => "Хот-спот выключен · для запуска нажмите «Включить хот-спот»",
                "InTransition" => "Windows меняет состояние хот-спота…",
                _ => "Проверьте состояние хот-спота в параметрах Windows"
            };
        }
        catch (MobileHotspotException) { hotspotState = "Unknown"; text = "Состояние хот-спота недоступно · откройте параметры Windows"; }
        finally { readingHotspot = false; }
        if (!closing && !exitPending)
        {
            foreach (var label in hotspotStateLabels) label.Text = text + (hotspotManualHint.Length > 0 ? "\n" + hotspotManualHint : "");
            RefreshHotspotPowerLabels();
            RefreshHotspotButtons();
        }
    }

    private async Task HotspotDetailsAsync()
    {
        var content = new StackPanel { Spacing = 12 };
        QrArtwork? artwork = null;
        var image = new Image();
        try
        {
            try
            {
                var info = await mobileHotspot.ReadAsync();
                if (closing || exitPending) return;
                content.Children.Add(Paragraph(info.State switch { "On" => "Мобильный хот-спот включён", "Off" => "Мобильный хот-спот выключен", _ => "Windows меняет состояние хот-спота" }));
                try
                {
                    artwork = await CreateQrArtworkAsync(WifiQr.Content(info.Name, info.Password));
                    SetQrArtwork(image, artwork);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, "QR-код подключения к Wi-Fi");
                    content.Children.Add(QrPreview(image));
                    content.Children.Add(Paragraph("Сканируйте камерой телефона, чтобы подключиться к Wi-Fi. QR-код содержит пароль сети."));
                }
                catch (ProfileEditException error) { content.Children.Add(Paragraph(error.Message)); }
                content.Children.Add(new TextBox { Header = "Имя сети Wi-Fi", Text = info.Name, IsReadOnly = true });
                var password = new SecretBox { Header = "Пароль Wi-Fi", Password = info.Password, IsReadOnly = true };
                Help(password, "Пароль из настроек мобильного хот-спота Windows. Нажмите значок глаза, чтобы показать его.");
                content.Children.Add(password);
                var copy = new Button { Content = "Копировать пароль", IsEnabled = info.Password.Length > 0 };
                Help(copy, "Копировать пароль без истории и синхронизации буфера обмена.");
                copy.Click += (_, _) =>
                {
                    try
                    {
                        var data = new DataPackage(); data.SetText(password.Password);
                        copy.Content = Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false })
                            ? "Пароль скопирован" : "Не удалось скопировать";
                    }
                    catch { copy.Content = "Не удалось скопировать"; }
                };
                content.Children.Add(copy);
                content.Children.Add(Paragraph("Для интернета через VPN дождитесь статуса «Раздача VPN готова». Подключение к Wi-Fi само по себе VPN не включает."));
            }
            catch (MobileHotspotException error) { content.Children.Add(Paragraph(error.Message)); }
            if (closing || exitPending) return;
            var dialog = Dialog("Мобильный хот-спот Windows", new ScrollViewer { Content = content, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, "Параметры Windows", preferredWidth: 520);
            dialog.CloseButtonText = "Закрыть";
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) await OpenHotspotSettingsAsync();
        }
        finally { image.Source = null; artwork?.Dispose(); }
    }

    private async Task StartHotspotAsync(bool forVpn)
    {
        if (hotspotStarting) return;
        hotspotStarting = true;
        RefreshHotspotButtons();
        hotspotManualHint = "";
        int slot = profiles.SelectedSlot;
        string selected = forVpn ? vpnSharingInterfaceId : proxyInterfaceId;
        long choiceRevision = vpnSharingChoiceRevision;
        try
        {
            MobileHotspotInfo? info = null;
            try { info = await mobileHotspot.ReadAsync(); } catch (MobileHotspotException) { }
            if (closing || exitPending) return;
            if (info?.State != "On")
            {
                var current = await client.CallAsync(new());
                if (closing || exitPending || profiles.SelectedSlot != slot) return;
                Update(current);
                // Starting Windows tethering changes ICS. Never race an active
                // tunnel or replace the guarded sharing lease behind its back.
                if (!current.Ok || snapshot == null || snapshot.Sharing != null || !HotspotCanStopWithoutInterruptingConnection())
                    throw new ProfileEditException("Перед включением хот-спота отключите подключение TARVIS. Если раздача защищена, сначала верните обычную раздачу в разделе «Подключение».");
                if (forVpn) await PrepareHotspotPowerAsync(true);
                info = await mobileHotspot.StartAsync(forVpn ? slot : null);
            }
            else if (forVpn) await PrepareHotspotPowerAsync(true);
            if (closing || exitPending) return;
            if (forVpn && (profiles.SelectedSlot != slot || choiceRevision != vpnSharingChoiceRevision)) return;
            if (forVpn && !vpnSharingToggle.IsOn) { mobileHotspot.RequestStop(slot); return; }
            bool SelectionChanged() => closing || exitPending || profiles.SelectedSlot != slot ||
                (forVpn && choiceRevision != vpnSharingChoiceRevision) || selected != (forVpn ? vpnSharingInterfaceId : proxyInterfaceId);
            string found = "";
            var started = System.Diagnostics.Stopwatch.StartNew();
            var limit = TimeSpan.FromSeconds(forVpn ? 15 : 6);
            while (started.Elapsed < limit)
            {
                var remaining = limit - started.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                bool fresh;
                try { fresh = await LoadNetworkCandidatesAsync().WaitAsync(remaining); }
                catch (TimeoutException) { break; }
                if (SelectionChanged()) return;
                if (forVpn && !vpnSharingToggle.IsOn) { mobileHotspot.RequestStop(slot); return; }
                if (!fresh) throw new ProfileEditException("Служба не предоставила список сетей. Повторите обновление.");
                found = forVpn ? ProxyNetworkPresentation.ReadySharingChoice(selected, networkCandidates ?? []) :
                    ProxyNetworkPresentation.HotspotChoice(networkCandidates ?? []);
                if (found.Length > 0) break;
                await Task.Delay(500);
            }
            if (SelectionChanged()) return;
            if (forVpn && !vpnSharingToggle.IsOn) { mobileHotspot.RequestStop(slot); return; }
            if (forVpn && mode.SelectedIndex != 0) return;
            if (!forVpn && (proxyAccess.SelectedIndex == 0 || mode.SelectedIndex == 0)) return;
            if (forVpn && selected.Length > 0)
            {
                if (found.Length == 0)
                    throw new ProfileEditException("Хот-спот включён. Выбранная сеть пока недоступна для раздачи VPN. Выбор сохранён. Дождитесь подходящего IPv4-адреса и обновите сети.");
                ShowSuccess("Хот-спот включён. Выбранная сеть раздачи доступна.");
                return;
            }
            if (found.Length > 0)
            {
                if (forVpn) { vpnSharingInterfaceId = found; RefreshVpnSharingNetworks(); }
                else { proxyInterfaceId = found; RefreshProxyNetworks(); }
                ProfileFieldsChanged();
                ShowSuccess("Хот-спот включён, сеть выбрана. Сохраните профиль и подключите TARVIS.");
            }
            else
                throw new ProfileEditException("Хот-спот включён, но Windows пока не определила его сеть для TARVIS. Обновите список сетей. Имя и пароль доступны в параметрах хот-спота.");
        }
        catch (MobileHotspotException error)
        {
            RecordActionFailure(error, new("Включить хот-спот", "Параметры профиля", slot, "warning"),
                VpnSharingPolicy.KnownCode(error.Code) ? error.Code : "sharing_mobile_failed", error.Message);
            hotspotManualHint = "Для ручного запуска нажмите «Точка доступа Windows». Затем обновите сети.";
            if (notification != null)
            {
                notification.Severity = InfoBarSeverity.Warning;
                notice.Text = hotspotNotice = error.Message;
                notification.ActionButton = Button("Точка доступа Windows", OpenHotspotSettingsAsync);
            }
        }
        finally
        {
            hotspotStarting = false; await RefreshHotspotStateAsync();
            if (forVpn && hotspotState == "Off") await PrepareHotspotPowerAsync(false);
        }
    }

    private bool HotspotCanStopWithoutInterruptingConnection() => snapshot?.State is "disconnected" or "error" or "vpn_conflict";

    private async Task StopCreatedHotspotAsync()
    {
        if (!mobileHotspot.RequestStop(profiles.SelectedSlot)) return;
        var reply = await client.CallAsync(new());
        if (closing || exitPending) return;
        Update(reply);
        if (!reply.Ok || snapshot == null) throw new ProfileEditException("Сначала дождитесь ответа службы подключения. Хот-спот пока оставлен включённым.");
        if (!HotspotCanStopWithoutInterruptingConnection())
        {
            if (snapshot.Mode != "vpn" && snapshot.ProxyAccess != "device")
            {
                var confirmed = snapshot;
                if (await Dialog("Выключить хот-спот?", Paragraph("Устройства потеряют подключение к сетевому прокси. Сам прокси останется включённым."), "Выключить").ShowAsync() != ContentDialogResult.Primary)
                { mobileHotspot.KeepRunning(profiles.SelectedSlot); return; }
                // An unrelated start/stop must not turn this confirmation into
                // permission to interrupt a newer tunnel.
                var latest = await client.CallAsync(new());
                Update(latest);
                if (!latest.Ok || snapshot?.InstanceId != confirmed.InstanceId || snapshot.Generation != confirmed.Generation) return;
            }
            else
            {
                ShowSuccess("Хот-спот будет выключен после отключения VPN. При повторном включении раздачи он останется работать.");
                return;
            }
        }
        await StopOwnedHotspotNowAsync();
    }

    private async Task StopOwnedHotspotNowAsync()
    {
        try
        {
            bool stopped = await mobileHotspot.StopOwnedAsync();
            if (closing || exitPending) return;
            if (stopped) ShowSuccess("Хот-спот, включённый приложением, выключен.");
            NetworksChanged();
            await RefreshHotspotStateAsync();
        }
        catch (MobileHotspotException error) { throw new ProfileEditException(error.Message); }
    }
}

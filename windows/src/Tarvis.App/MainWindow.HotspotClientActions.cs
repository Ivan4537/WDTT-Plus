using System.Net;
using System.Net.Sockets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private static string WindowsHotspotDeviceName(MobileHotspotClient device) =>
        device.Name.Length > 0 ? device.Name : "Устройство";

    private static string HotspotDeviceName(MobileHotspotClient device, string? key) =>
        HotspotDeviceNames.Read(key) ?? WindowsHotspotDeviceName(device);

    private MenuFlyout HotspotDeviceMenu(MobileHotspotClient device, string? key, Guid? lease)
    {
        var menu = new MenuFlyout();
        var rename = MenuAction("Переименовать", () => key == null ? Task.CompletedTask : RenameHotspotDeviceAsync(device, key));
        rename.IsEnabled = key != null;
        if (key == null) Help(rename, "Своё имя можно сохранить, когда Windows сообщит MAC-адрес устройства.");
        menu.Items.Add(rename);
        var status = MenuAction("Состояние устройства", () => ShowHotspotDeviceStatusAsync(device, key, lease));
        status.Icon = OutlineIcon("Сведения о клиенте");
        menu.Items.Add(status);
        menu.Items.Add(MenuAction("Проверить интернет с устройства", () => ShowHotspotInternetCheckAsync(lease)));
        menu.Opened += (_, _) => openHotspotClientMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (openHotspotClientMenu != menu) return;
            openHotspotClientMenu = null;
            if (hotspotClientDetailsVisible) RenderHotspotClients(hotspotClientSample);
        };
        return menu;
    }

    private void CloseHotspotClientMenu()
    {
        var menu = openHotspotClientMenu;
        openHotspotClientMenu = null;
        menu?.Hide();
    }

    private async Task RenameHotspotDeviceAsync(MobileHotspotClient device, string key)
    {
        string? saved = HotspotDeviceNames.Read(key);
        var name = new TextBox
        {
            Header = "Своё имя", Text = saved ?? "", PlaceholderText = WindowsHotspotDeviceName(device),
            MaxLength = HotspotDeviceNames.NameLimit
        };
        var fields = new StackPanel { Spacing = 8, Children = { Paragraph(device.MacAddress), name } };
        if (saved != null) fields.Children.Add(Paragraph("Очистите поле, чтобы вернуть исходное имя."));
        var dialog = Dialog("Переименовать устройство", fields, "Сохранить");
        ValidateForm(dialog, () =>
        {
            string value = name.Text.Trim();
            if (value.Any(char.IsControl)) throw new ProfileEditException("Введите имя в одну строку.");
            if (value != (saved ?? "")) HotspotDeviceNames.Save(key, value);
        });
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || closing) return;
        displayedHotspotClients = null;
        if (hotspotClientDetailsVisible) RenderHotspotClients(hotspotClientSample);
    }

    private async Task ShowHotspotDeviceStatusAsync(MobileHotspotClient device, string? key, Guid? lease)
    {
        var title = Paragraph(HotspotDeviceName(device, key));
        title.FontWeight = FontWeights.SemiBold;
        var connection = Paragraph("");
        var address = Paragraph("");
        var guidance = Paragraph("");
        var transport = Paragraph("");
        var fields = new StackPanel { Spacing = 10, Children = { title, connection, address, guidance, transport } };

        void UpdateStatus()
        {
            bool hotspotReady = lease.HasValue && lease == ActiveHotspotClientLease();
            var clients = hotspotReady && hotspotClientLease == lease ? hotspotClientSample?.Devices : null;
            var current = clients?.FirstOrDefault(candidate => key != null
                ? HotspotDeviceNames.Key(candidate.MacAddress) == key
                : candidate == device);
            connection.Text = !hotspotReady ? "Раздача VPN сейчас не активна для этой сети."
                : clients == null ? "Windows пока не предоставила список устройств."
                : current == null ? "Windows сейчас не показывает это устройство в списке."
                : "Windows видит устройство в сети хот-спота.";
            bool hasIpv4 = IPAddress.TryParse(current?.Address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;
            bool linkLocal = hasIpv4 && current!.Address.StartsWith("169.254.", StringComparison.Ordinal);
            address.Text = current == null ? "" : !hasIpv4 ? "Windows пока не видит IPv4 этого устройства."
                : linkLocal ? $"Локальный IPv4 · {ip}" : $"IPv4 · {ip}";
            guidance.Text = current != null && (!hasIpv4 || linkLocal)
                ? "Если нужен автоматический адрес, проверьте, что в настройках этой Wi-Fi сети выбран DHCP, затем переподключитесь."
                : "";
            transport.Text = hotspotReady && ConnectionPresentation.MobileWaitingForTransport(snapshot)
                ? "Хот-спот ожидает канал VPN." : "";
            foreach (var line in new[] { address, guidance, transport })
                line.Visibility = line.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        var dialog = Dialog("Состояние устройства", fields);
        refreshHotspotClientDialog = UpdateStatus;
        try { UpdateStatus(); await dialog.ShowAsync(); }
        finally { refreshHotspotClientDialog = null; }
    }
}

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private Border? hotspotClientsSection;
    private readonly StackPanel hotspotClientRows = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly TextBlock hotspotClientCount = Paragraph(""), hotspotClientsHint = Paragraph("");
    private IReadOnlyList<MobileHotspotClient>? displayedHotspotClients;
    private MenuFlyout? openHotspotClientMenu;
    private Action? refreshHotspotClientDialog;
    private Guid? hotspotClientLease;
    private MobileHotspotClients? hotspotClientSample;
    private bool hotspotClientDetailsVisible;
    private bool readingHotspotClients;
    private long nextHotspotClientRead;

    private FrameworkElement HotspotClientsView()
    {
        var title = Paragraph("Устройства хот-спота");
        title.FontWeight = FontWeights.SemiBold;
        hotspotClientCount.VerticalAlignment = VerticalAlignment.Center;
        hotspotClientCount.Opacity = .75;
        var header = new Grid { ColumnSpacing = 12, Children = { title, hotspotClientCount } };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(hotspotClientCount, 1);
        hotspotClientsHint.Opacity = .75;
        var border = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}' BorderThickness='0,1,0,0' Padding='0,12,0,0' Visibility='Collapsed'/>");
        border.Child = new StackPanel { Spacing = 8, Children = { header, hotspotClientRows, hotspotClientsHint } };
        return hotspotClientsSection = border;
    }

    private Guid? ActiveHotspotClientLease() =>
        !closing && !exitPending && !stoppingConnection && uiServiceAvailable &&
        ConnectionPresentation.CanShowHotspotCredentials(snapshot) ? snapshot!.Sharing!.LeaseId : null;

    private void RefreshHotspotClients()
    {
        var lease = ActiveHotspotClientLease();
        bool showDetails = lease.HasValue && hotspotClientsSection != null && currentSection == "Подключение" &&
            WindowAttention.IsDisplayed(this);
        if (!showDetails && tray == null) lease = null;
        if (hotspotClientLease != lease)
        {
            CloseHotspotClientMenu();
            hotspotClientLease = lease;
            hotspotClientSample = null;
            nextHotspotClientRead = 0;
        }
        if (hotspotClientDetailsVisible != showDetails)
        {
            hotspotClientDetailsVisible = showDetails;
            hotspotClientsSection!.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
            if (showDetails) nextHotspotClientRead = 0;
            else
            {
                CloseHotspotClientMenu();
                if (hotspotClientSample != null) hotspotClientSample = hotspotClientSample with { Devices = null };
                RenderHotspotClients(null);
            }
        }
        if (showDetails && nextHotspotClientRead == 0)
            RenderHotspotClients(hotspotClientSample, pending: true);
        if (lease is Guid current && !readingHotspotClients && Environment.TickCount64 >= nextHotspotClientRead)
            _ = ReadHotspotClientsAsync(current, showDetails);
        refreshHotspotClientDialog?.Invoke();
    }

    private async Task ReadHotspotClientsAsync(Guid lease, bool includeDevices)
    {
        readingHotspotClients = true;
        nextHotspotClientRead = Environment.TickCount64 + (long)timer.Interval.TotalMilliseconds;
        try
        {
            var list = await mobileHotspot.ReadVpnClientsAsync(lease, includeDevices);
            if (hotspotClientLease != lease || ActiveHotspotClientLease() != lease) return;
            if (!hotspotClientDetailsVisible && list != null) list = list with { Devices = null };
            hotspotClientSample = list;
            if (hotspotClientDetailsVisible)
            {
                if (!includeDevices) nextHotspotClientRead = 0;
                RenderHotspotClients(list, pending: !includeDevices);
            }
            RefreshTray();
        }
        finally { readingHotspotClients = false; }
    }

    private void RenderHotspotClients(MobileHotspotClients? list, bool pending = false)
    {
        refreshHotspotClientDialog?.Invoke();
        hotspotClientCount.Text = list == null ? "" : list.Maximum > 0 ? $"{list.Count} из {list.Maximum}" : $"{list.Count}";
        IReadOnlyList<MobileHotspotClient> devices = list?.Devices ?? [];
        hotspotClientsHint.Text = list switch
        {
            _ when pending => "Получаем список устройств…",
            null => "Windows пока не предоставила данные об устройствах.",
            { Count: 0 } => "Устройств пока нет.",
            _ when devices.Count == 0 => "Windows видит подключение. Сведения об устройствах пока недоступны.",
            _ when list.Count > devices.Count => "Windows ещё не передала сведения обо всех устройствах.",
            _ => ""
        };
        hotspotClientsHint.Visibility = hotspotClientsHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (openHotspotClientMenu != null) return;
        if (displayedHotspotClients?.SequenceEqual(devices) == true) return;
        displayedHotspotClients = devices;
        hotspotClientRows.Children.Clear();
        foreach (var device in devices)
        {
            string? key = HotspotDeviceNames.Key(device.MacAddress);
            var name = Paragraph(HotspotDeviceName(device, key));
            name.FontWeight = FontWeights.SemiBold;
            var labels = new StackPanel { Spacing = 2, Children = { name } };
            var identifiers = string.Join(" · ", new[] { device.Address, device.MacAddress }.Where(value => value.Length > 0));
            if (identifiers.Length > 0)
            {
                var details = Paragraph(identifiers);
                details.FontSize = 12;
                details.Opacity = .75;
                labels.Children.Add(details);
            }
            var icon = OutlineIcon("Сеть", 16);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnSpacing = 10, Children = { icon, labels } };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(labels, 1);
            var tile = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleFillColorSecondaryBrush}' CornerRadius='6' Padding='8,6'/>");
            tile.Child = row;
            var item = new ContentControl
            {
                Content = tile, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsTabStop = true, ContextFlyout = HotspotDeviceMenu(device, key, hotspotClientLease)
            };
            AutomationProperties.SetName(item, name.Text);
            hotspotClientRows.Children.Add(item);
        }
        hotspotClientRows.Visibility = devices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

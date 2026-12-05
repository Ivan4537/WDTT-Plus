using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox proxyAccess = new() { Header = "Где использовать прокси", ItemsSource = new[] { "Этот компьютер", "Устройства в сети", "Компьютер и сеть" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox proxyNetworkChoice = new() { Header = "Сеть, к которой подключены устройства", PlaceholderText = "Выберите хот-спот или общую сеть", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock proxyNetworkHint = Paragraph("");
    private FrameworkElement? proxyNetworkFields;
    private string proxyInterfaceId = "";
    private bool updatingProxyNetworks;
    private int proxyNetworksRefreshQueued;
    private sealed record ProxyNetworkChoice(string Id, string Label, bool Available = true);

    private FrameworkElement ProxySettingsView()
    {
        proxyNetworkChoice.DropDownClosed += (_, _) => RefreshProxyNetworks();
        System.Net.NetworkInformation.NetworkAddressChangedEventHandler changed = (_, _) =>
        {
            if (Interlocked.Exchange(ref proxyNetworksRefreshQueued, 1) != 0) return;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref proxyNetworksRefreshQueued, 0);
                if (!closing && !proxyNetworkChoice.IsDropDownOpen && !vpnSharingNetwork.IsDropDownOpen) NetworksChanged();
            })) Interlocked.Exchange(ref proxyNetworksRefreshQueued, 0);
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += changed;
        Closed += (_, _) => System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= changed;
        proxyNetworkChoice.SelectionChanged += (_, _) =>
        {
            if (updatingProxyNetworks) return;
            if (proxyNetworkChoice.SelectedItem is ComboBoxItem { Tag: ProxyNetworkChoice item }) proxyInterfaceId = item.Id;
            RefreshProxyNetworkHint(); ProfileFieldsChanged();
        };
        proxyAccess.SelectionChanged += (_, _) =>
        {
            if (!loading && proxyAccess.SelectedIndex > 0)
            {
                proxyAuth.IsChecked = true;
                if (proxyUser.Text.Length == 0) proxyUser.Text = "tarvis";
                if (proxyPassword.Password.Length == 0) GenerateProxyPassword();
                RefreshProxyNetworks();
            }
            RefreshProxySettings(); ProfileFieldsChanged();
        };
        proxyNetworkFields = FormSection("Прокси для других устройств", "Выберите сеть, к которой подключены устройства: хот-спот Windows или общую сеть роутера.",
            proxyNetworkChoice, proxyNetworkHint,
            HotspotControls(false),
            TwoColumns(Button("Обновить сети", () => { RefreshProxyNetworks(); return Task.CompletedTask; }), Button("Точка доступа Windows", OpenHotspotSettingsAsync)));
        Help(proxyAccess, "Компьютер и сеть могут использовать один прокси одновременно. HTTP и SOCKS5 включаются независимо от варианта доступа.");
        Help(proxyNetworkChoice, "Для телефона через хот-спот выберите сеть раздачи Windows. Для общей сети роутера — Ethernet или Wi-Fi этого компьютера. Выбор не меняет хот-спот и IP-адреса устройств.");
        Help(proxyAuth, "Для устройств в сети вход обязателен. Для локального доступа его можно отключить.");
        proxyCredentials = FormSection("Вход в прокси", "", TwoColumns(proxyUser, proxyPassword),
            Button("Создать пароль", () => { GenerateProxyPassword(); return Task.CompletedTask; }, "Создать новый случайный пароль. Прежний заменится в форме; действующий прокси изменится после сохранения и переподключения."));
        return Details("Настройки прокси", TwoColumns(proxyAccess, proxy), proxyNetworkFields, proxyAuth, proxyCredentials, proxyUdp);
    }

    private void GenerateProxyPassword() => proxyPassword.Password = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18));
    private static async Task OpenHotspotSettingsAsync()
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-mobilehotspot")))
            throw new ProfileEditException("Не удалось открыть точку доступа Windows. Откройте «Сеть и Интернет → Мобильный хот-спот» вручную.");
    }
    private void RefreshProxyNetworks()
    {
        updatingProxyNetworks = true;
        bool suggested = false;
        try
        {
            var networks = CurrentNetworks();
            var choices = networks.Select(value => new ProxyNetworkChoice(value.InterfaceId, ProxyNetworkPresentation.Label(value), ProxyNetworkPresentation.Ready(value))).ToList();
            if (!loading && !hotspotStarting && mode.SelectedIndex != 0 && proxyAccess.SelectedIndex > 0 && proxyInterfaceId.Length == 0 && networkCandidates != null)
            { proxyInterfaceId = ProxyNetworkPresentation.InitialChoice(networks); suggested = proxyInterfaceId.Length > 0; }
            if (proxyInterfaceId.Length > 0 && choices.All(value => value.Id != proxyInterfaceId)) choices.Add(new(proxyInterfaceId, "Сохранённая сеть недоступна", false));
            if (proxyNetworkChoice.ItemsSource is ComboBoxItem[] previous && previous.Select(value => (ProxyNetworkChoice)value.Tag).SequenceEqual(choices))
            {
                proxyNetworkChoice.SelectedItem = previous.FirstOrDefault(value => ((ProxyNetworkChoice)value.Tag).Id == proxyInterfaceId);
                RefreshProxyNetworkHint(); return;
            }
            var items = choices.Select(value => new ComboBoxItem { Content = value.Label, Tag = value, IsEnabled = value.Available }).ToArray();
            foreach (var item in items) Help(item, ((ProxyNetworkChoice)item.Tag).Label);
            proxyNetworkChoice.ItemsSource = items;
            proxyNetworkChoice.SelectedItem = items.FirstOrDefault(value => ((ProxyNetworkChoice)value.Tag).Id == proxyInterfaceId);
            RefreshProxyNetworkHint();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        { proxyNetworkHint.Text = "Windows не предоставила список сетей. Повторите обновление."; }
        finally { updatingProxyNetworks = false; if (suggested) ProfileFieldsChanged(); }
    }
    private void RefreshProxyNetworkHint()
    {
        var network = CurrentNetwork(proxyInterfaceId);
        proxyNetworkHint.Text = ProxyNetworkPresentation.Hint(network);
    }
    private void RefreshProxySettings()
    {
        bool lan = proxyAccess.SelectedIndex > 0;
        if (proxyNetworkFields != null) proxyNetworkFields.Visibility = lan ? Visibility.Visible : Visibility.Collapsed;
        proxyAuth.IsEnabled = !lan;
        if (proxyCredentials != null) proxyCredentials.Visibility = proxyAuth.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        proxyPassword.Header = lan ? "Пароль прокси · от 12 символов" : "Пароль прокси";
        proxyUdp.Visibility = mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
    }
}

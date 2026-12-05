using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox routingMode = new() { Header = "Маршрутизация IPv4", ItemsSource = new[] { "Весь IPv4 через VPN", "Через VPN только указанные адреса", "Указанные адреса обходят VPN" }, SelectedIndex = 0 };
    private readonly TextBox routingRules = new() { Header = "IPv4, CIDR, диапазоны и точные домены", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 180, MaxLength = 12000 };
    private readonly ComboBox routingDns = DnsPicker();
    private readonly TextBlock routingDnsCategory = new() { FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap };
    private VpnDnsPreset SelectedDns => (routingDns.SelectedItem as ComboBoxItem)?.Tag as VpnDnsPreset ?? VpnDnsPresets.All[0];
    private static ComboBox DnsPicker()
    {
        var picker = new ComboBox { Header = "DNS через VPN", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var preset in VpnDnsPresets.All)
        {
            var item = new ComboBoxItem { Content = preset.Title, Tag = preset };
            Help(item, DnsHelp(preset)); picker.Items.Add(item);
        }
        picker.SelectedIndex = 0; return picker;
    }
    private static string DnsHelp(VpnDnsPreset preset) => preset.Description + (string.IsNullOrEmpty(preset.Addresses) ? "" : "\nАдреса: " + preset.Addresses.Replace(",", ", ")) + "\nПрименяется при следующем подключении VPN. DNS остаётся внутри VPN; локальный прокси не меняется.";
    private void RefreshDnsPresentation()
    {
        var preset = SelectedDns;
        if (customDnsRow != null) customDnsRow.Visibility = preset.Custom ? Visibility.Visible : Visibility.Collapsed;
        routingDnsCategory.Text = preset.Custom ? "Ручной ввод · до четырёх IPv4" : preset.Smart ? "Smart DNS · сторонний провайдер" : string.IsNullOrEmpty(preset.Addresses) ? "Из настроек VPN-сервера" : "Обычный DNS";
        Help(routingDns, DnsHelp(preset)); Help(routingDnsCategory, DnsHelp(preset));
    }
    private readonly TextBox routingCustomDns = new() { Header = "DNS IPv4 через запятую", MaxLength = 64 };
    private void WireRouting()
    {
        applicationMode.SelectionChanged += (_, _) => { RefreshApplicationRouting(); ProfileFieldsChanged(); };
        Help(routingCustomDns, "От одного до четырёх DNS IPv4 через запятую. DNS-запросы остаются в VPN. URL DoH/DoT не поддерживаются.");
        routingMode.SelectionChanged += (_, _) => { if (!loading && routingMode.SelectedIndex != 0 && routingRulesRow is Expander details) details.IsExpanded = true; ProfileFieldsChanged(); };
        routingDns.SelectionChanged += (_, _) => { ProfileFieldsChanged(); };
        routingRules.TextChanged += (_, _) => { ProfileFieldsChanged(); };
        routingCustomDns.TextChanged += (_, _) => { ProfileFieldsChanged(); };
    }
    private void LoadRouting(Profile profile)
    {
        routingMode.SelectedIndex = profile.Routing.Mode switch { "include" => 1, "exclude" => 2, _ => 0 };
        routingRules.Text = string.Join('\n', profile.Routing.Rules);
        var preset = VpnDnsPresets.ForSaved(profile.Routing.Dns);
        routingDns.SelectedItem = routingDns.Items.OfType<ComboBoxItem>().Single(x => ReferenceEquals(x.Tag, preset));
        routingCustomDns.Text = profile.Routing.Dns;
        LoadApplicationRouting(profile);
    }
    private RoutingOptions ReadRouting() => new()
    {
        Mode = routingMode.SelectedIndex switch { 1 => "include", 2 => "exclude", _ => "all" },
        Rules = RoutingRules.ParseInput(routingRules.Text, routingMode.SelectedIndex != 0),
        Dns = VpnDnsPresets.Value(SelectedDns, routingCustomDns.Text), Applications = ReadApplicationRouting()
    };
    private void ShowRoutingSection()
    {
        routingRulesRow = Details("Адреса и домены", routingRules,
            Paragraph("Через запятую или с новой строки: 192.168.1.10, 192.168.0.0/16, 192.168.1.10-192.168.1.30 или example.com. URL и маски * не поддерживаются. Пустой список означает весь IPv4."));
        ((Expander)routingRulesRow).IsExpanded = routingMode.SelectedIndex != 0 || routingRules.Text.Length > 0;
        AddCard("Трафик через VPN", "Правила действуют в системном VPN после переподключения. IPv6 блокируется.", routingMode, routingRulesRow);
        AddCard("Приложения", "Разделите трафик программ между VPN и обычным интернет-подключением.", ApplicationRoutingView());
        customDnsRow = routingCustomDns;
        AddCard("DNS", "Наведите на вариант, чтобы узнать его особенности и адреса. DNS остаётся в VPN даже при исключении его IP.", routingDns, routingDnsCategory, customDnsRow);
        AddCard("Правила для другого профиля", "", Button("Скопировать правила в другой профиль", CopyRoutingAsync,
            "Скопировать режимы маршрутизации, адреса, приложения и DNS. Собственные настройки другого профиля заменяются только после подтверждения."));
        body.Children.Add(Details("Как применяются правила",
            Paragraph("Домены разрешаются в IPv4 при подключении через физическую сеть. При ошибке DNS запуск останавливается. Если адреса домена изменились, подключитесь заново. Локальный прокси системные маршруты не меняет.")));
    }
}

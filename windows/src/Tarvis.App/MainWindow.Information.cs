using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Text;
using Windows.ApplicationModel.DataTransfer;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    // Read-only reports use quiet rows, not nested cards. Values remain selectable.
    private static TextBlock Selectable(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private static TextBlock InformationHeading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) };
    private static FrameworkElement InformationRows(params (string Name, string Value)[] rows)
    {
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(148) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var cells = new List<(TextBlock Label, TextBlock Value)>();
        foreach (var (name, value) in rows)
        {
            int index = grid.RowDefinitions.Count; grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = Paragraph(name); label.Opacity = .7;
            var text = Selectable(string.IsNullOrWhiteSpace(value) ? "Не задано" : value);
            if (name.Contains("DNS", StringComparison.OrdinalIgnoreCase))
            {
                string explanation = name == "Перехват DNS"
                    ? "Параметр совместимых клиентов. В системном VPN Windows DNS остаётся защищён независимо от этого значения."
                    : "DNS преобразует имена сайтов в IP-адреса. В режиме VPN запросы DNS передаются через защищённое подключение.";
                Help(label, explanation); Help(text, explanation);
            }
            Grid.SetRow(label, index); Grid.SetRow(text, index); Grid.SetColumn(text, 1);
            grid.Children.Add(label); grid.Children.Add(text);
            cells.Add((label, text));
        }
        bool stacked = false;
        grid.SizeChanged += (_, args) =>
        {
            bool next = args.NewSize.Width < 380;
            if (next == stacked) return;
            stacked = next; grid.RowDefinitions.Clear();
            grid.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(148);
            grid.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            for (int i = 0; i < cells.Count; i++)
            {
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                if (stacked) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetRow(cells[i].Label, stacked ? i * 2 : i);
                Grid.SetRow(cells[i].Value, stacked ? i * 2 + 1 : i);
                Grid.SetColumn(cells[i].Value, stacked ? 0 : 1);
                cells[i].Label.Margin = new Thickness(0, stacked && i > 0 ? 6 : 0, 0, 0);
            }
        };
        return grid;
    }
    private static FrameworkElement InformationView(string report)
    {
        var panel = new StackPanel { Spacing = 8 };
        var rows = new List<(string, string)>();
        void Flush() { if (rows.Count > 0) { panel.Children.Add(InformationRows(rows.ToArray())); rows.Clear(); } }
        foreach (string line in report.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && colon == line.Length - 1) { Flush(); panel.Children.Add(InformationHeading(line.TrimEnd(':'))); }
            else if (colon > 0 && colon < 65 && !char.IsDigit(line[0])) rows.Add((line[..colon], line[(colon + 1)..].Trim()));
            else { Flush(); panel.Children.Add(Selectable(line)); }
        }
        Flush();
        return panel;
    }
    private static FrameworkElement TrafficView(string report)
    {
        // The bounded admin parser supplies localized display values, never raw JSON.
        var lines = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 5 || lines.Skip(1).Any(x => !x.Contains(" / "))) return Selectable(report);
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 10, HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        void Row(string period, string down, string up, bool heading = false)
        {
            int index = grid.RowDefinitions.Count; grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            int column = 0;
            foreach (string value in new[] { period, down, up })
            {
                var text = Selectable(value); if (heading) { text.FontWeight = FontWeights.SemiBold; text.IsTextSelectionEnabled = false; }
                if (column > 0) text.TextAlignment = TextAlignment.Right;
                Grid.SetRow(text, index); Grid.SetColumn(text, column++); grid.Children.Add(text);
            }
        }
        Row("Период", "Принято", "Отправлено", true);
        foreach (string line in lines.Skip(1)) { var parts = line.Split(':', 2); var values = parts[1].Trim().Split(" / "); Row(parts[0], values[0], values[1]); }
        return TableScroll(grid);
    }
    private static FrameworkElement ServerSettingsInformation(AdminServerSettings settings, ServerAccess target)
    {
        var clean = new Redactor([target.Password, target.MainPassword, target.PrivateKey, target.Passphrase]);
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(InformationRows(("DNS", clean.Clean(settings.Dns)),
            ("Порты новых ссылок", settings.Ports.Replace(",", " / ")),
            ("Адрес новых ссылок", settings.PublicHost == "auto" ? "Определяется автоматически" : clean.Clean(settings.PublicHost)),
            ("Текущий адрес", settings.EffectiveHost.Length == 0 ? "Сервер ещё не определил адрес" : clean.Clean(settings.EffectiveHost)),
            ("Лимит клиентов", settings.Limit.ToString()), ("Активных клиентов", settings.ActiveClients.ToString()),
            ("Срок истёк", settings.ExpiredClients.ToString()), ("Сохранено истёкших", settings.RetainedClients.ToString()),
            ("Устройств без владельца", settings.OrphanDevices.ToString())));
        panel.Children.Add(InformationHeading("Трафик сервера"));
        panel.Children.Add(TrafficView(string.Join('\n', settings.Traffic.Split('\n').Select(clean.Clean))));
        return panel;
    }
    private static void CopySensitive(string value, TextBlock feedback)
    {
        try
        {
            var data = new DataPackage(); data.SetText(value);
            bool copied = Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            feedback.Text = copied ? "Скопировано в буфер обмена." : "Не удалось скопировать. Повторите попытку.";
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { feedback.Text = "Буфер обмена занят. Повторите попытку."; }
    }
    private static FrameworkElement OwnerInformation(AdminOwnerProfile owner, ServerAccess target)
    {
        var clean = new Redactor(new[] { target.Password, target.MainPassword, target.PrivateKey, target.Passphrase, owner.Hashes, owner.SecondaryHash }
            .Concat(owner.Hashes.Split(',')).Concat(owner.SecondaryHash.Split(',')));
        string Safe(string text) => clean.Clean(text);
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(InformationRows(("Название", Safe(owner.Name.Length == 0 ? "Не задано" : owner.Name)),
            ("Потоков на хеш", owner.Workers.ToString()), ("Протокол", owner.Protocol.ToUpperInvariant()),
            ("Порты · DTLS / WG / локальный", owner.Ports.Replace(",", " / ")), ("Порт приложения", owner.ListenPort.ToString()),
            ("SNI", Safe(owner.Sni.Length == 0 ? "Автоматически" : owner.Sni)),
            ("Перехват DNS", owner.NoDns ? "Выключен" : "Включён"),
            ("DNS VPN", Safe(owner.DnsSelection == "profile" ? "Из профиля VPN" : owner.DnsSelection == "custom" ? owner.DnsCustom : VpnDnsPresets.All.FirstOrDefault(preset => preset.Key == owner.DnsSelection)?.Title ?? owner.DnsSelection)),
            ("VK-хеши", $"Основные: {(owner.Hashes.Length == 0 ? "нет" : "сохранены")}; резервные: {(owner.SecondaryHash.Length == 0 ? "нет" : "сохранены")}"),
            ("Устройства", owner.Devices.ToString()), ("Обновлено", AdminBackupStatus.Date(owner.UpdatedAt))));
        panel.Children.Add(InformationHeading("Трафик владельца")); panel.Children.Add(TrafficView(owner.Traffic));
        return panel;
    }
}

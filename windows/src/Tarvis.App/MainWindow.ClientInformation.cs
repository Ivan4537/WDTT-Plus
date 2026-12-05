using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Text;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private ContentDialog ClientDialog(string title, FrameworkElement content, string? primary = null)
        => Dialog(title, content, primary, preferredWidth: 640);

    private static Redactor ClientRedactor(AdminClientInfo client, ServerAccess access) => new(
        new[] { access.Password, access.MainPassword, access.PrivateKey, access.Passphrase, client.Password, client.Hashes }.Concat(client.Hashes.Split(',')));

    private static FrameworkElement ClientIdentity(AdminClientInfo client, Redactor clean)
    {
        var panel = new StackPanel { Spacing = 4 };
        var name = Selectable(clean.Clean(client.Title)); name.FontWeight = FontWeights.SemiBold; name.FontSize = 18;
        panel.Children.Add(name);
        var status = Paragraph(client.StatusLabel); status.Opacity = .7; panel.Children.Add(status);
        return panel;
    }

    private static FrameworkElement ClientOverview(AdminClientInfo client, Redactor clean, bool ports = false)
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(ClientIdentity(client, clean));
        var rows = new List<(string, string)> { ("Срок доступа", client.ExpiryLabel), ("Устройство", client.Bound ? "Привязано" : "Не привязано") };
        if (ports) rows.Add(("Порты · DTLS / WG / локальный", client.Ports.Replace(",", " / ")));
        panel.Children.Add(InformationRows(rows.ToArray()));
        return panel;
    }

    private static FrameworkElement ClientLimitsInformation(ClientLimits value)
    {
        string Speed(long rate) => rate == 0 ? "Без ограничения" : ClientAdministration.Amount(rate, 1000) + " Мбит/с";
        string Volume(long bytes) => bytes == 0 ? "Без ограничения" : ClientAdministration.QuotaAmount(bytes);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(value.Split
            ? InformationRows(("Режим квоты", "Раздельно: приём и отдача"),
                ("Квота приёма", Volume(value.DownloadQuotaBytes)), ("Квота отдачи", Volume(value.UploadQuotaBytes)))
            : InformationRows(("Квота трафика", Volume(value.QuotaBytes))));
        panel.Children.Add(ClientQuotaUsage(value));
        panel.Children.Add(InformationRows(("Скорость приёма", Speed(value.DownloadKbps)), ("Скорость отдачи", Speed(value.UploadKbps))));
        if (value.Exhausted) panel.Children.Add(Paragraph("Квота исчерпана. Передача данных остановлена."));
        if (value.QuotaHeld) panel.Children.Add(Paragraph("Передача приостановлена на время переноса."));
        return panel;
    }

    private static FrameworkElement ClientQuotaUsage(ClientLimits value)
    {
        var panel = new StackPanel { Spacing = 8 };
        var rows = new List<(string, string)> { ("Израсходовано всего", ClientAdministration.QuotaAmount(value.UsedBytes)) };
        if (value.DirectionalState)
        {
            rows.Add(("Приём", ClientAdministration.QuotaAmount(value.DownloadUsedBytes)));
            rows.Add(("Отдача", ClientAdministration.QuotaAmount(value.UploadUsedBytes)));
        }
        panel.Children.Add(InformationRows(rows.ToArray()));
        if (value.Split && value.Unattributed > 0)
            panel.Children.Add(Paragraph("Прежний расход без разделения по направлениям: " + ClientAdministration.QuotaAmount(value.Unattributed) + ". Он входит в общий расход и учитывается в обеих квотах."));
        return panel;
    }

    private static string ClientLimitsSummary(ClientLimits value)
    {
        if (value.Exhausted) return "Квота исчерпана";
        if (value.QuotaHeld) return "Передача приостановлена";
        string Direction(string label, long used, long quota) => label + ": " + ClientAdministration.QuotaAmount(used) +
            (quota == 0 ? " · без ограничения" : " из " + ClientAdministration.QuotaAmount(quota));
        if (value.Split) return Direction("Приём", value.DownloadUsedBytes + value.Unattributed, value.DownloadQuotaBytes) + "\n" +
            Direction("Отдача", value.UploadUsedBytes + value.Unattributed, value.UploadQuotaBytes);
        return value.QuotaBytes > 0 ? Direction("Квота", value.UsedBytes, value.QuotaBytes) : "";
    }

    private static FrameworkElement ClientHistoryEntries(AdminClientInfo client, Redactor clean)
    {
        var panel = new StackPanel { Spacing = 12 };
        if (client.History.Count == 0) { panel.Children.Add(Paragraph("Привязок устройства ещё не было.")); return panel; }
        foreach (var entry in client.History.Reverse())
        {
            if (panel.Children.Count > 0) panel.Children.Add((Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Height='1' Background='{ThemeResource DividerStrokeColorDefaultBrush}' Margin='0,4'/>"));
            var name = Selectable(clean.Clean(entry.Name.Length == 0 ? "Устройство без названия" : entry.Name)); name.FontWeight = FontWeights.SemiBold;
            panel.Children.Add(name);
            var rows = new List<(string, string)> { ("Состояние", entry.Status switch { "active" => "Привязано", "unbound" => "Отвязано", "denied_mismatch" => "Попытка входа с другого устройства", _ => "Другое событие" }) };
            if (entry.BoundAt > 0) rows.Add(("Привязано", AdminBackupStatus.Date(entry.BoundAt)));
            if (entry.UnboundAt > 0) rows.Add(("Отвязано", AdminBackupStatus.Date(entry.UnboundAt)));
            if (entry.EventAt > 0 && entry.EventAt != entry.BoundAt && entry.EventAt != entry.UnboundAt) rows.Add(("Дата события", AdminBackupStatus.Date(entry.EventAt)));
            if (entry.Address.Length > 0) rows.Add(("Адрес VPN", clean.Clean(entry.Address)));
            if (entry.Country.Length > 0) rows.Add(("Страна", clean.Clean(entry.Country)));
            if (entry.DeviceId.Length > 0) rows.Add(("ID устройства", clean.Clean(entry.DeviceId)));
            panel.Children.Add(InformationRows(rows.ToArray()));
            if (entry.Note.Length > 0) panel.Children.Add(Selectable(clean.Clean(entry.Note)));
        }
        return panel;
    }

    private static FrameworkElement ClientHistoryInformation(AdminClientInfo client, ServerAccess target)
    {
        var clean = ClientRedactor(client, target);
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(ClientOverview(client, clean));
        var rows = new List<(string, string)>();
        if (client.DeviceName.Length > 0) rows.Add(("Название устройства", clean.Clean(client.DeviceName)));
        if (client.LastSeen > 0) rows.Add(("Последняя связь", AdminBackupStatus.Date(client.LastSeen)));
        if (rows.Count > 0) panel.Children.Add(InformationRows(rows.ToArray()));
        panel.Children.Add(InformationHeading("Трафик")); panel.Children.Add(TrafficView(client.Traffic));
        panel.Children.Add(InformationHeading($"История привязок · {client.History.Count}"));
        panel.Children.Add(ClientHistoryEntries(client, clean));
        return panel;
    }
}

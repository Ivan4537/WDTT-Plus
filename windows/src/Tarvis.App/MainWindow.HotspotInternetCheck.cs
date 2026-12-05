using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task ShowHotspotInternetCheckAsync(Guid? lease)
    {
        if (!lease.HasValue || ActiveHotspotClientLease() != lease || snapshot is not { VpnInterfaceIndex: > 0 } current)
            throw new ProfileEditException("Дождитесь готовности раздачи VPN, затем повторите проверку.");

        using var artwork = await CreateQrArtworkAsync(HotspotInternetCheck.Url);
        if (closing || exitPending) return;
        var image = new Image();
        SetQrArtwork(image, artwork);
        image.Width = 188;
        image.Height = image.Width * artwork.Aspect;
        AutomationProperties.SetName(image, "QR-код проверки внешнего IPv4");
        var url = Paragraph(HotspotInternetCheck.Url);
        url.IsTextSelectionEnabled = true;
        url.HorizontalAlignment = HorizontalAlignment.Center;
        var phone = new TextBox { Header = "Строка ip= с телефона", PlaceholderText = "ip=203.0.113.10", MaxLength = 64 };
        var reference = Paragraph("");
        var result = Paragraph("");
        var fields = new StackPanel
        {
            Spacing = 10, Children =
            {
                Paragraph("Откройте QR-код камерой устройства в Wi-Fi хот-спота. На время проверки отключите мобильные данные."),
                QrPreview(image), url, reference, phone, result
            }
        };

        using var cancellation = new CancellationTokenSource();
        IPAddress? vpnAddress = null;
        bool queryFailed = false;
        bool CurrentRuntime() => ActiveHotspotClientLease() == lease && SameSpeedTestConnection(snapshot, current) &&
            snapshot?.VpnInterfaceIndex == current.VpnInterfaceIndex;

        void UpdateResult()
        {
            if (!CurrentRuntime())
            {
                cancellation.Cancel();
                reference.Text = "Подключение изменилось. Запустите проверку заново.";
                phone.IsEnabled = false;
                result.Visibility = Visibility.Collapsed;
                return;
            }
            reference.Text = vpnAddress != null ? $"Внешний IPv4 TARVIS · {vpnAddress}"
                : queryFailed ? "Не удалось получить внешний IPv4 через TARVIS. Проверьте туннель и откройте проверку заново."
                : "Получаем внешний IPv4 через TARVIS…";
            result.Text = phone.Text.Trim().Length == 0 ? ""
                : HotspotInternetCheck.ParseAddress(phone.Text) is not { } actual ? "Введите IPv4 или строку ip= со страницы на телефоне."
                : vpnAddress == null ? ""
                : vpnAddress.Equals(actual) ? "Адреса совпали. Запрос с телефона вышел с того же IPv4, что и TARVIS."
                : "Адреса различаются. Проверьте сеть Wi-Fi, мобильные данные и VPN на телефоне.";
            result.Visibility = result.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task ReadReferenceAsync()
        {
            try { vpnAddress = await HotspotInternetCheck.ReadVpnAddressAsync(current.VpnInterfaceIndex, cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception error) when (error is HttpRequestException or IOException or SocketException or NetworkInformationException or OperationCanceledException)
            { queryFailed = true; }
            if (!cancellation.IsCancellationRequested) UpdateResult();
        }

        var dialog = Dialog("Проверка интернета на устройстве", fields);
        Task query = Task.CompletedTask;
        phone.TextChanged += (_, _) => UpdateResult();
        dialog.Opened += (_, _) => { UpdateResult(); if (!cancellation.IsCancellationRequested) query = ReadReferenceAsync(); };
        refreshHotspotClientDialog = UpdateResult;
        try { UpdateResult(); await dialog.ShowAsync(); }
        finally
        {
            refreshHotspotClientDialog = null;
            cancellation.Cancel();
            await query;
        }
    }
}

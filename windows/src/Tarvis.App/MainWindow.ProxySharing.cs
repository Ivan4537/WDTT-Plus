using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ProxySharing proxySharing = new();
    private readonly StackPanel proxySharingRows = new() { Spacing = 12 };
    private FrameworkElement? proxySharingCard;
    private string proxySharingKey = "";
    private ContentDialog? proxyQrDialog;
    private bool loadingProxyDetails;
    private string attemptedProxyDetails = "";

    private void BuildProxySharingCard()
    {
        proxySharingKey = "";
        proxySharingCard = Card("Подключение к прокси", "Выберите адрес для нужного устройства и укажите его в программе с поддержкой прокси.", proxySharingRows);
        proxySharingCard.Visibility = Visibility.Collapsed;
        body.Children.Add(proxySharingCard);
    }

    private void RefreshProxySharingCard()
    {
        var current = CurrentProxySharing();
        string key = ProxySharingKey(current);
        if (current != null && current.Authentication && !current.CredentialsIncluded && !loadingProxyDetails && attemptedProxyDetails != key && currentSection == "Подключение")
        { attemptedProxyDetails = key; _ = LoadProxyDetailsAsync(current); }
        if (key == proxySharingKey) return;
        proxySharingKey = key;
        proxyQrDialog?.Hide();
        if (proxySharingCard == null) return;
        proxySharingCard.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        proxySharingRows.Children.Clear();
        if (current == null) return;
        if (current.Authentication)
            proxySharingRows.Children.Add(Paragraph(current.CredentialsIncluded
                ? "Вход по логину и паролю. Ссылка и QR-код содержат эти данные."
                : "Вход по логину и паролю. В ссылке и QR их нет — введите их в подключаемой программе."));
        if (current.Authentication && !current.CredentialsIncluded)
            proxySharingRows.Children.Add(Button(loadingProxyDetails ? "Получаем данные входа…" : "Загрузить данные входа", () =>
            { if (!loadingProxyDetails) { attemptedProxyDetails = ""; RefreshProxySharingCard(); } return Task.CompletedTask; }, "Получить реквизиты действующего прокси из локальной службы."));
        foreach (var endpoint in current.Options.GroupBy(value => value.Host))
        {
            var panel = new StackPanel { Spacing = 8 };
            var first = endpoint.First(); string host = first.Host;
            panel.Children.Add(ActionRow(first.Local ? "Этот компьютер" : "Устройства в сети", first.Address, "Копировать адрес",
                () => { CopySensitive(CurrentProxyOption(key, first.Protocol, host).Address, proxySharingFeedback); return Task.CompletedTask; }));
            foreach (var option in endpoint)
            {
                string protocol = option.Protocol == "socks5" ? "SOCKS5" : "HTTP";
                var buttons = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 3, ItemWidth = 190, ItemHeight = 48 };
                buttons.Children.Add(Button("Копировать ссылку", () => { CopySensitive(CurrentProxyOption(key, option.Protocol, host).Link, proxySharingFeedback); return Task.CompletedTask; }, "Ссылка " + protocol + " для импорта в поддерживающую её программу."));
                buttons.Children.Add(Button("Показать QR", () => ShowProxyQrAsync(key, option.Protocol, host), first.Local ? "Этот адрес подходит только программам на данном компьютере." : "Сканировать на устройстве в выбранной сети. Для Telegram выберите ссылку Telegram в окне QR."));
                if (option.Protocol == "socks5") buttons.Children.Add(Button("Открыть в Telegram", async () =>
                {
                    var value = CurrentProxyOption(key, option.Protocol, host);
                    if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(value.TelegramLink)))
                        throw new ProfileEditException("Telegram не открыл ссылку прокси. Установите Telegram Desktop или введите адрес прокси вручную.");
                }, "Открыть SOCKS5 в Telegram на этом компьютере. Подключение подтверждается в Telegram."));
                else if (first.Local) buttons.Children.Add(Button("Настройки Windows", async () =>
                {
                    _ = CurrentProxyOption(key, option.Protocol, host);
                    if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-proxy")))
                        throw new ProfileEditException("Не удалось открыть настройки Windows. Откройте «Сеть и Интернет → Прокси» вручную.");
                }, "Открыть ручную настройку HTTP-прокси Windows. При отключении TARVIS прокси нужно выключить и в Windows."));
                panel.Children.Add(FormSection(protocol, "", buttons));
            }
            proxySharingRows.Children.Add(panel);
        }
        if (current.Credentials is { } credentials)
        {
            var user = new TextBox { Header = "Логин", Text = credentials.Username, IsReadOnly = true };
            var password = new SecretBox { Header = "Пароль", Password = credentials.Password, IsReadOnly = true };
            proxySharingRows.Children.Add(Details("Данные для ручной настройки", TwoColumns(user, password),
                TwoColumns(Button("Копировать логин", () => { _ = CurrentProxyOption(key, current.Options[0].Protocol, current.Options[0].Host); CopySensitive(credentials.Username, proxySharingFeedback); return Task.CompletedTask; }),
                    Button("Копировать пароль", () => { _ = CurrentProxyOption(key, current.Options[0].Protocol, current.Options[0].Host); CopySensitive(credentials.Password, proxySharingFeedback); return Task.CompletedTask; }))));
        }
        if (current.Options.Any(value => !value.Local))
            proxySharingRows.Children.Add(Button("Устройство не подключается?", ShowProxyFirewallAsync,
                "Проверить доступ из выбранной сети и повторить добавление правил брандмауэра Windows."));
        proxySharingFeedback.Text = "";
        proxySharingRows.Children.Add(proxySharingFeedback);
    }

    private readonly TextBlock proxySharingFeedback = Paragraph("");
    private ProxyShareState? CurrentProxySharing() => proxySharing.Current(uiServiceAvailable ? snapshot : null,
        snapshot?.Slot is >= 0 and < 3 ? profiles.Profiles[snapshot.Slot.Value].DisplayName : "");
    private string ProxySharingKey(ProxyShareState? value) => value == null ? "" : $"{value.InstanceId}:{value.Generation}:{snapshot!.Mode}:{snapshot.ProxyPort}:{snapshot.ProxyAccess}:{snapshot.ProxyLanAddress}:{value.Authentication}:{value.CredentialsIncluded}:{value.Options[0].Name}";
    private ProxyShareOption CurrentProxyOption(string expected, string protocol, string host)
    {
        var current = CurrentProxySharing();
        if (closing || exitPending || current == null || expected != ProxySharingKey(current))
            throw new ProfileEditException("Прокси остановился или изменился. Подключите его и скопируйте актуальные параметры.");
        return current.Options.Single(value => value.Protocol == protocol && value.Host == host);
    }

    private async Task LoadProxyDetailsAsync(ProxyShareState expected)
    {
        loadingProxyDetails = true;
        try
        {
            var reply = await client.CallAsync(new() { Operation = "proxy_details", ExpectedRuntime = new(expected.InstanceId, expected.Generation) });
            if (!closing && !exitPending && reply.Ok && reply.Proxy != null && snapshot is { } current)
                proxySharing.RememberDetails(reply.Proxy, current);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException) { }
        finally { loadingProxyDetails = false; if (!closing) { proxySharingKey = ""; RefreshProxySharingCard(); } }
    }

    private async Task ShowProxyQrAsync(string expected, string protocol, string host)
    {
        var value = CurrentProxyOption(expected, protocol, host);
        using var initialArtwork = await CreateQrArtworkAsync(ProxySharing.Content(value));
        var artwork = initialArtwork;
        _ = CurrentProxyOption(expected, protocol, host);
        var panel = new StackPanel { Spacing = 12 };
        var format = new ComboBox { Header = "QR-код для", ItemsSource = new[] { "Приложений с импортом прокси", "Telegram" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (protocol == "socks5") panel.Children.Add(format);
        panel.Children.Add(Paragraph(value.Name));
        panel.Children.Add(Paragraph((protocol == "socks5" ? "SOCKS5" : "HTTP") + " · " + value.Address));
        var codeImage = new Image(); SetQrArtwork(codeImage, artwork);
        panel.Children.Add(QrPreview(codeImage));
        panel.Children.Add(Paragraph(value.Local ? "Этот адрес подходит только данному компьютеру." : "Подключите устройство к выбранной сети. Для входа используется пароль прокси."));
        var dialog = Dialog("QR-код прокси", new ScrollViewer { Content = panel, MaxHeight = 560, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, "Копировать ссылку", preferredWidth: 520);
        dialog.CloseButtonText = "Закрыть"; dialog.DefaultButton = ContentDialogButton.Primary;
        int revision = 0;
        format.SelectionChanged += async (_, _) =>
        {
            int expectedRevision = ++revision;
            QrArtwork? next = null;
            try
            {
                var option = CurrentProxyOption(expected, protocol, host);
                next = await CreateQrArtworkAsync(ProxySharing.Content(option, format.SelectedIndex == 1));
                _ = CurrentProxyOption(expected, protocol, host);
                if (revision == expectedRevision && ReferenceEquals(proxyQrDialog, dialog))
                {
                    var previous = artwork; artwork = next; next = null;
                    SetQrArtwork(codeImage, artwork); previous.Dispose();
                }
            }
            catch (Exception error) when (error is ProfileEditException or System.Runtime.InteropServices.COMException or ArgumentException)
            { dialog.Hide(); proxySharingFeedback.Text = "Не удалось обновить QR-код. Повторите действие после готовности прокси."; }
            finally { next?.Dispose(); }
        };
        proxyQrDialog = dialog;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var option = CurrentProxyOption(expected, protocol, host);
                CopySensitive(protocol == "socks5" && format.SelectedIndex == 1 ? option.TelegramLink : option.Link, proxySharingFeedback);
            }
        }
        finally { if (ReferenceEquals(proxyQrDialog, dialog)) proxyQrDialog = null; artwork.Dispose(); }
    }
}

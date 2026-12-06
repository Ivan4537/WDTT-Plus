using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly TextBlock diagnosticsState = new() { FontSize = 21, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock diagnosticsConnection = Paragraph(""), diagnosticsNetwork = Paragraph(""), diagnosticsTransport = Paragraph("");
    private readonly InfoBar diagnosticsInternet = new() { IsOpen = true, IsClosable = false };
    private readonly StackPanel diagnosticsResults = new() { Spacing = 8 };
    private readonly StackPanel diagnosticsTechnical = new() { Spacing = 16 };
    private string? renderedTechnicalReport;
    private ProxyCheck? renderedDiagnosticCheck;

    private void BuildDiagnosticsPage()
    {
        AddCard("Подключение сейчас", "Состояние действующего подключения. Настройки выбранного профиля сами по себе не включают VPN.",
            diagnosticsState, diagnosticsConnection,
            TwoColumns(DiagnosticValue("Физическая сеть", diagnosticsNetwork), DiagnosticValue("Транспорт", diagnosticsTransport)));
        BuildTrafficCard();
        AddCard("Проверка интернета", "Готовность VPN и доступ в интернет проверяются отдельно.", diagnosticsInternet, ProbeControls(), diagnosticsResults);
        AddCard("Отчёт о подключении", "Для ошибок VPN, прокси, звонков ВК и раздачи. Состояние сети, результат последней проверки и журнал включены автоматически. Можно сохранить и при неудачном подключении.",
            TwoColumns(Button("Сохранить отчёт подключения", () => SaveReportAsync(false, networkReport: true)), Button("Копировать отчёт подключения", () => CopyDiagnosticsAsync(true))),
            Button("Сообщить о проблеме", OpenIssueChooserAsync));
        body.Children.Add(Details("Технические сведения",
            Paragraph("Контрольный адрес: " + ProxyDiagnostics.Target + ". Это страница проверки связи Cloudflare. Запрос выполняется через действующий VPN или локальный прокси только по кнопке проверки. Его результат показывает доступность этого адреса, а не всех сайтов."), diagnosticsTechnical));
        RefreshDiagnosticsPresentation();
    }

    private static StackPanel DiagnosticValue(string label, TextBlock value)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = label, Opacity = .7, TextWrapping = TextWrapping.Wrap }); panel.Children.Add(value); return panel;
    }

    private void RefreshDiagnosticsPresentation()
    {
        RefreshTrafficPresentation();
        bool ready = uiServiceAvailable && snapshot?.State is "vpn_ready" or "proxy_ready";
        bool active = uiServiceAvailable && ConnectionPresentation.CanStop(snapshot?.State);
        diagnosticsState.Text = !uiServiceAvailable ? LocalServiceAccess.Title(serviceAccessCode) : snapshot == null ? "Проверяем службу…" : StatusText.State(snapshot.State == "hash_check_complete" ? "disconnected" : snapshot.State);
        diagnosticsConnection.Text = TeamsDiagnostics.Current(snapshot) != null || VkConnectionIssue.FromSnapshot(snapshot).Length > 0 ? ConnectionPresentation.Summary(snapshot) : snapshot?.State == "other_user_active" ? StatusText.Error("other_windows_user") : active ? (snapshot!.Slot is >= 0 and < 3 ? "Действующий профиль: «" + profiles.Profiles[snapshot.Slot.Value].DisplayName + "». " : "") +
            (snapshot.Mode == "vpn" ? "VPN для Windows." : "Прокси для программ и устройств, настроенных на него.") :
            !uiServiceAvailable ? LocalServiceAccess.Message(serviceAccessCode) : "Подключение не запущено. Сначала настройте профиль и нажмите «Подключить» на главном экране.";
        diagnosticsNetwork.Text = !active ? "Будет определена при подключении" : snapshot!.InterfaceType switch
        { "Ethernet" => "Проводная сеть", "Wireless80211" => "Wi-Fi", _ => "Тип сети не передан службой" };
        diagnosticsTransport.Text = !active ? "Не запущен" : snapshot!.State == "connecting" ? "Устанавливается соединение…" : snapshot.PendingCaptchas > 0 ? "Ожидает CAPTCHA" :
            !ready ? ConnectionPresentation.Summary(snapshot) : "Активен · " + RuntimePathSample.Describe(snapshot.TransportPath);
        ProxyCheck? current = ready && ConnectionDiagnostics.IsCurrent(snapshot, proxyCheck, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ? proxyCheck : null;
        bool success = current != null && ConnectionDiagnostics.Successful(current.Results);
        diagnosticsInternet.Severity = current == null ? InfoBarSeverity.Informational : success ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        diagnosticsInternet.Title = current == null ? ready ? "Интернет ещё не проверен" : "Проверка пока недоступна" : success ? "Проверка пройдена" : "Проверка обнаружила ограничения";
        diagnosticsInternet.Message = current == null ? ready ? "Нажмите «Проверить подключение». Готовность транспорта не подтверждает прохождение интернет-трафика." : "Подключите VPN или прокси и дождитесь готовности. Отчёт можно сохранить уже сейчас." :
            "Проверено в " + DateTimeOffset.FromUnixTimeSeconds(current.CheckedAt).ToLocalTime().ToString("HH:mm:ss") + ". Результат относится к этому подключению и действует две минуты.";
        string report = DiagnosticReport.Build(snapshot, proxyCheck);
        if (report != renderedTechnicalReport)
        {
            renderedTechnicalReport = report; diagnosticsTechnical.Children.Clear();
            diagnosticsTechnical.Children.Add(InformationView(report));
        }
        if (ReferenceEquals(renderedDiagnosticCheck, current)) return;
        renderedDiagnosticCheck = current; diagnosticsResults.Children.Clear();
        foreach (var result in current?.Results ?? [])
        {
            string label = result.Protocol switch { "dns_config" => "Настройка DNS", "dns" => "Разрешение имени сайта", "route" => "Маршрут через VPN", "vpn" => "HTTPS через VPN", "socks5" => "HTTPS через SOCKS5", "http" => "HTTPS через HTTP-прокси", _ => "Проверка" };
            string detail = StatusText.Probe(result.Code);
            if (result.Milliseconds > 0) detail += $" · {result.Milliseconds} мс";
            if (result.HttpStatus is >= 100 and <= 599) detail += $" · HTTP {result.HttpStatus}";
            var line = InformationRows((label, detail));
            Help(line, "Результат отдельного этапа текущей проверки. Это не проверка каждого сайта или каждого транспортного потока."); diagnosticsResults.Children.Add(line);
        }
    }
}

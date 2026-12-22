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
    private Button? checkedReportButton;

    private void BuildDiagnosticsPage()
    {
        AddCard("Подключение сейчас", "Состояние действующего подключения. Настройки выбранного профиля сами по себе не включают VPN.",
            diagnosticsState, diagnosticsConnection,
            TwoColumns(DiagnosticValue("Исходная сеть", diagnosticsNetwork), DiagnosticValue("Транспорт", diagnosticsTransport)));
        BuildTrafficCard();
        AddCard("Проверка интернета", "Готовность VPN и доступ в интернет проверяются отдельно.", diagnosticsInternet, ProbeControls(), diagnosticsResults);
        AddCard("Отчёт о подключении", "Для ошибок VPN, прокси, звонков ВК и раздачи. Состояние сети, результат последней проверки и журнал включены автоматически. Можно сохранить и при неудачном подключении.",
            checkedReportButton = Button("Проверить и сохранить отчёт", SaveCheckedConnectionReportAsync,
                "Запустить проверку DNS, маршрутов и HTTPS, затем сохранить её результат вместе с отчётом. Проверка выполняется по нажатию этой кнопки."),
            TwoColumns(Button("Сохранить отчёт подключения", () => SaveReportAsync(false, networkReport: true)), Button("Копировать отчёт подключения", () => CopyDiagnosticsAsync(true))),
            Button("Сообщить о проблеме", OpenIssueChooserAsync));
        body.Children.Add(Details("Технические сведения",
            Paragraph("Контрольный адрес: " + ProxyDiagnostics.Target + ". Это страница проверки связи Cloudflare. Запрос выполняется через действующий VPN или локальный прокси только по кнопке проверки. Его результат показывает доступность этого адреса, а не всех сайтов."), diagnosticsTechnical));
        RefreshDiagnosticsPresentation();
    }

    private async Task SaveCheckedConnectionReportAsync()
    {
        await ProbeAsync();
        if (!closing && !exitPending) await SaveReportAsync(false, networkReport: true);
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
        if (checkedReportButton != null) checkedReportButton.IsEnabled = ready;
        diagnosticsState.Text = !uiServiceAvailable ? LocalServiceAccess.Title(serviceAccessCode) : snapshot == null ? "Проверяем службу…" : StatusText.State(snapshot.State == "hash_check_complete" ? "disconnected" : snapshot.State);
        diagnosticsConnection.Text = snapshot?.State == "error" || TeamsDiagnostics.Current(snapshot) != null || VkConnectionIssue.FromSnapshot(snapshot).Length > 0 ? ConnectionPresentation.Summary(snapshot) : snapshot != null && RoutingDiagnostics.SkippedCount(snapshot) > 0 ? RoutingDiagnostics.PartialMessage(RoutingDiagnostics.SkippedCount(snapshot)) : snapshot?.State == "other_user_active" ? StatusText.Error("other_windows_user") : active ? (snapshot!.Slot is >= 0 and < 3 ? "Действующий профиль: «" + profiles.Profiles[snapshot.Slot.Value].DisplayName + "». " : "") +
            (snapshot.Mode == "vpn" ? "VPN для Windows." : "Прокси для программ и устройств, настроенных на него.") :
            !uiServiceAvailable ? LocalServiceAccess.Message(serviceAccessCode) : "Подключение не запущено. Сначала настройте профиль и нажмите «Подключить» на главном экране.";
        diagnosticsNetwork.Text = !active ? "Будет определена при подключении" : NetworkAccessPolicy.InterfaceLabel(snapshot!.InterfaceType);
        diagnosticsTransport.Text = !active ? "Не запущен" : snapshot!.State == "connecting" ? "Устанавливается соединение…" : snapshot.PendingCaptchas > 0 ? "Ожидает CAPTCHA" :
            !ready ? ConnectionPresentation.Summary(snapshot) : string.IsNullOrEmpty(snapshot.TransportPath) ? "Рабочий канал не подтверждён" : "Активен · " + RuntimePathSample.Describe(snapshot.TransportPath);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ProxyCheck? previous = ready && ConnectionDiagnostics.IsForConnection(snapshot, proxyCheck, now) ? proxyCheck : null;
        ProxyCheck? current = ConnectionDiagnostics.IsCurrent(snapshot, previous, now) ? previous : null;
        bool success = current != null && ConnectionDiagnostics.Successful(current.Results);
        diagnosticsInternet.Severity = current == null ? InfoBarSeverity.Informational : success ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        diagnosticsInternet.Title = current == null ? previous != null ? "Результат проверки устарел" : ready ? "Интернет ещё не проверен" : "Проверка пока недоступна" : success ? "Проверка пройдена" : "Проверка обнаружила ограничения";
        diagnosticsInternet.Message = current == null ? previous != null ? "Последняя проверка: " + DateTimeOffset.FromUnixTimeSeconds(previous.CheckedAt).ToLocalTime().ToString("HH:mm:ss") +
            ". Ниже сохранены её результаты. Повторите проверку, чтобы узнать текущее состояние." : ready ? "Нажмите «Проверить подключение». Готовность транспорта не подтверждает прохождение интернет-трафика." : "Подключите VPN или прокси и дождитесь готовности. Отчёт можно сохранить уже сейчас." :
            "Проверено в " + DateTimeOffset.FromUnixTimeSeconds(current.CheckedAt).ToLocalTime().ToString("HH:mm:ss") + ". Результат относится к этому подключению и действует две минуты.";
        string report = DiagnosticReport.Build(snapshot, proxyCheck);
        if (report != renderedTechnicalReport)
        {
            renderedTechnicalReport = report; diagnosticsTechnical.Children.Clear();
            diagnosticsTechnical.Children.Add(InformationView(report));
        }
        if (ReferenceEquals(renderedDiagnosticCheck, previous)) return;
        renderedDiagnosticCheck = previous; diagnosticsResults.Children.Clear();
        foreach (var result in previous?.Results ?? [])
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

using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly TextBlock downloadSpeed = TrafficNumber(), uploadSpeed = TrafficNumber();
    private readonly TextBlock downloadedTraffic = Paragraph(""), uploadedTraffic = Paragraph(""), trafficSession = Paragraph("");
    private readonly TextBlock speedTestStatus = Paragraph("");
    private readonly TextBlock speedTestAvailability = Paragraph("");
    private readonly TextBlock measuredDownload = TrafficNumber(), measuredUpload = TrafficNumber(), measuredContext = Paragraph("");
    private readonly StackPanel measuredResult = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private string measuredProfile = "", measuredNote = "";
    private DateTimeOffset measuredAt;
    private readonly ProgressBar speedTestProgress = new() { IsIndeterminate = false, Visibility = Visibility.Collapsed };
    private Button? speedTestStart;
    private SessionTrafficSnapshot? renderedTraffic;
    private string? renderedTrafficState;
    private bool trafficRendered, renderedTrafficFresh, renderedTrafficService;
    private CancellationTokenSource? speedTestCancellation;
    private ServiceSnapshot? speedTestRuntime, measuredRuntime;
    private string speedTestStopReason = "";
    private const string SpeedTestChanged = "Подключение изменилось. Замер остановлен; после подключения запустите его заново.";
    private const string SpeedTestQuotaHint = "Сервер ограничил передачу данных. Замер будет доступен после снятия ограничения.";
    private const string SpeedTestRoutingHint = "Для замера нужен VPN без правил отдельных приложений. Измените режим маршрутизации и подключитесь заново. Счётчики трафика работают и в текущем режиме.";

    private static TextBlock TrafficNumber() => new() { Text = "—", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private void BuildTrafficCard()
    {
        var down = new StackPanel { Spacing = 6 }; down.Children.Add(Paragraph("↓ Приём")); down.Children.Add(downloadSpeed); down.Children.Add(downloadedTraffic);
        var up = new StackPanel { Spacing = 6 }; up.Children.Add(Paragraph("↑ Отправка")); up.Children.Add(uploadSpeed); up.Children.Add(uploadedTraffic);
        var values = Columns(down, up, 440);
        Help(values, "Скорость вычисляется по локальным счётчикам каждые 1–2 секунды, без тестовых загрузок. Учитываются IP-пакеты через TARVIS, включая их заголовки; служебный обмен TURN/WireGuard и трафик в обход туннеля не учитываются. Объём может отличаться от счётчиков провайдера.");
        AddCard("Скорость и трафик", "Текущее использование действующего VPN или прокси.", values, trafficSession);
        speedTestStart = new Button { Content = "Измерить скорость", HorizontalAlignment = HorizontalAlignment.Left };
        Help(speedTestStart, "Замер приёма и отправки через действующий TARVIS. До 512 МБ тестовых данных; можно отменить этой же кнопкой.");
        speedTestStart.Click += async (_, _) =>
        {
            if (speedTestCancellation is { } active) { speedTestStart.Content = "Отменяем…"; speedTestStart.IsEnabled = false; speedTestStopReason = "Замер остановлен. Повторить его можно вручную."; active.Cancel(); }
            else await MeasureConnectionSpeedAsync();
        };
        var resultDown = new StackPanel { Spacing = 6 }; resultDown.Children.Add(Paragraph("↓ Приём")); resultDown.Children.Add(measuredDownload);
        var resultUp = new StackPanel { Spacing = 6 }; resultUp.Children.Add(Paragraph("↑ Отправка")); resultUp.Children.Add(measuredUpload);
        measuredResult.Children.Add(new TextBlock { Text = "Последний замер", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        measuredResult.Children.Add(Columns(resultDown, resultUp, 440)); measuredResult.Children.Add(measuredContext);
        AddCard("Замер скорости", "Тест через TARVIS до Cloudflare с прогревом и четырьмя потоками. До 512 МБ данных плюс служебный трафик; расходует квоту. Запускается только по кнопке, занимает до 70 секунд.",
            speedTestAvailability, speedTestStart, speedTestProgress, measuredResult, speedTestStatus);
        Closed += (_, _) => speedTestCancellation?.Cancel();
    }
    private static bool SameSpeedTestConnection(ServiceSnapshot? current, ServiceSnapshot expected) =>
        current != null && current.InstanceId == expected.InstanceId && current.Generation == expected.Generation && current.Slot == expected.Slot &&
        current.TransportEpoch == expected.TransportEpoch && current.State == expected.State && current.State is "vpn_ready" or "proxy_ready";

    private void StopSpeedTest(string reason)
    {
        if (speedTestCancellation is not { } active) return;
        speedTestStopReason = reason; active.Cancel();
    }

    private void RefreshTrafficPresentation()
    {
        bool ready = uiServiceAvailable && snapshot?.State is "vpn_ready" or "proxy_ready";
        string availability = speedTestCancellation != null || ready ? "" : "Для замера подключите VPN или прокси TARVIS и дождитесь готовности.";
        if (speedTestAvailability.Text != availability) speedTestAvailability.Text = availability;
        speedTestAvailability.Visibility = availability.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var t = snapshot?.Traffic;
        bool fresh = ready && t != null && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - t.SampledAt is >= 0 and <= 5000;
        bool renderValues = !trafficRendered || !ReferenceEquals(renderedTraffic, t) || renderedTrafficFresh != fresh ||
            renderedTrafficService != uiServiceAvailable || renderedTrafficState != snapshot?.State;
        if (renderValues)
        {
            trafficRendered = true; renderedTraffic = t; renderedTrafficFresh = fresh;
            renderedTrafficService = uiServiceAvailable; renderedTrafficState = snapshot?.State;
            downloadSpeed.Text = fresh && t!.DownloadBitsPerSecond is { } down ? DataRate.Format(down) : "—";
            uploadSpeed.Text = fresh && t!.UploadBitsPerSecond is { } up ? DataRate.Format(up) : "—";
            downloadedTraffic.Text = "За сессию: " + (t == null ? "—" : DataSize.Format(t.Downloaded));
            uploadedTraffic.Text = "За сессию: " + (t == null ? "—" : DataSize.Format(t.Uploaded));
        }
        bool blocked = ready && TrafficAvailability.Blocked(snapshot!.TrafficStatus);
        bool applicationRules = ready && snapshot!.State == "vpn_ready" && snapshot.RoutingMode.StartsWith("apps_", StringComparison.Ordinal);
        if (blocked && speedTestCancellation == null && speedTestStatus.Text != SpeedTestQuotaHint) speedTestStatus.Text = SpeedTestQuotaHint;
        else if (!blocked && applicationRules && speedTestCancellation == null && speedTestStatus.Text != SpeedTestRoutingHint) speedTestStatus.Text = SpeedTestRoutingHint;
        else if (!blocked && !applicationRules && speedTestStatus.Text is SpeedTestRoutingHint or SpeedTestQuotaHint) speedTestStatus.Text = "";
        if (renderValues) trafficSession.Text = t == null ? "Счётчики появятся после подключения." :
            (!uiServiceAvailable ? "Последние полученные данные" : ready ? fresh ? "Обновляется автоматически" : "Ожидаем свежие данные" : ConnectionPresentation.CanStopRuntime(snapshot) ? "Сессия приостановлена" : "Последняя сессия") + " · с " +
            DateTimeOffset.FromUnixTimeMilliseconds(t.StartedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm") + ". Новое подключение начинает новую сессию.";
        if (speedTestStart != null) speedTestStart.IsEnabled = !closing && !exitPending && (speedTestCancellation != null ? !speedTestCancellation.IsCancellationRequested : ready && !busy && !applicationRules && !blocked);
        if (measuredRuntime != null)
        {
            if (!uiServiceAvailable || !SameSpeedTestConnection(snapshot, measuredRuntime))
            {
                measuredRuntime = null; measuredResult.Visibility = Visibility.Collapsed;
                speedTestStatus.Text = "Подключение изменилось. Для нового подключения запустите замер заново.";
            }
            else
            {
                string context = "«" + measuredProfile + "» · " + measuredAt.ToString("dd.MM.yyyy HH:mm:ss") + "\nДля действующего подключения." + measuredNote;
                if (measuredContext.Text != context) measuredContext.Text = context;
            }
        }
        if (speedTestRuntime != null && (!uiServiceAvailable || !SameSpeedTestConnection(snapshot, speedTestRuntime))) { speedTestStopReason = SpeedTestChanged; speedTestCancellation?.Cancel(); }
        else if (speedTestRuntime != null && blocked) { speedTestStopReason = SpeedTestQuotaHint + " Замер остановлен."; speedTestCancellation?.Cancel(); }
    }
    private async Task MeasureConnectionSpeedAsync()
    {
        if (busy || closing || exitPending || speedTestCancellation != null) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        speedTestCancellation = cancel; speedTestStopReason = "";
        measuredRuntime = null; measuredResult.Visibility = Visibility.Collapsed;
        Help(speedTestStart!, "Остановить текущий замер скорости. Уже переданные данные останутся в расходе трафика.");
        speedTestStart!.Content = "Отменить замер"; speedTestStart.IsEnabled = true; speedTestProgress.IsIndeterminate = true; speedTestProgress.Visibility = Visibility.Visible;
        speedTestStatus.Text = "Проверяем действующее подключение…";
        try
        {
            var reply = await client.CallAsync(new(), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (closing || exitPending) return;
            if (!reply.Ok || reply.Snapshot is not { State: "vpn_ready" or "proxy_ready", Slot: >= 0 and < 3 } current)
            { speedTestStatus.Text = "Сначала подключите VPN или прокси и дождитесь готовности."; return; }
            if (current.State == "vpn_ready" && current.RoutingMode.StartsWith("apps_", StringComparison.Ordinal))
            { speedTestStatus.Text = "Для замера нужен VPN без правил отдельных приложений. Счётчики текущего трафика доступны независимо от замера."; return; }
            if (TrafficAvailability.Blocked(current.TrafficStatus)) { speedTestStatus.Text = SpeedTestQuotaHint; return; }
            speedTestRuntime = current;
            ProxyAccessDetails? proxyDetails = null;
            if (current.State == "proxy_ready")
            {
                var details = await client.CallAsync(new() { Operation = "proxy_details", ExpectedRuntime = new(current.InstanceId, current.Generation) }, cancel.Token);
                if (!details.Ok || details.Proxy is not { } access || access.InstanceId != current.InstanceId || access.Generation != current.Generation)
                    throw new ProfileEditException("Прокси изменился. Повторите замер после готовности подключения.");
                proxyDetails = access;
            }
            using HttpMessageHandler handler = current.State == "vpn_ready" ? SpeedTestNetwork.CreateVpnHandler(current.VpnInterfaceIndex) :
                ProxyDiagnostics.CreateMeasurementHandler(current.ProxyPort, current.Mode, current.ProxyAuthentication,
                    proxyDetails!.Username, proxyDetails.Password, ProxyNetworking.IncludesDevice(current.ProxyAccess) ? "127.0.0.1" : current.ProxyLanAddress);
            var progress = new Progress<SpeedTestProgress>(p =>
            {
                if (closing || speedTestCancellation != cancel || cancel.IsCancellationRequested) return;
                speedTestStatus.Text = (p.Stage switch { "warmup_download" => "Готовим приём", "warmup_upload" => "Готовим отправку", "download" => "Измеряем приём", _ => "Измеряем отправку" }) + " · " + DataSize.Format(p.Bytes);
            });
            async Task EnsureCurrent(CancellationToken token)
            {
                RpcResponse status;
                try { status = await client.CallAsync(new(), token); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
                catch { speedTestStopReason = "Служба подключения недоступна. Замер остановлен."; cancel.Cancel(); throw new OperationCanceledException(cancel.Token); }
                if (!status.Ok || !SameSpeedTestConnection(status.Snapshot, current)) { speedTestStopReason = SpeedTestChanged; cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); }
                if (TrafficAvailability.Blocked(status.Snapshot!.TrafficStatus)) { speedTestStopReason = SpeedTestQuotaHint + " Замер остановлен."; cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); }
            }
            var result = await ConnectionSpeedTest.RunAsync(handler, progress, cancel.Token, EnsureCurrent);
            await EnsureCurrent(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (closing || exitPending) return;
            measuredRuntime = current; measuredAt = DateTimeOffset.Now; measuredProfile = profiles.Profiles[current.Slot!.Value].DisplayName;
            measuredDownload.Text = DataRate.Format(result.Download.BitsPerSecond); measuredUpload.Text = DataRate.Format(result.Upload.BitsPerSecond);
            measuredNote = result.Download.Milliseconds < 5000 || result.Upload.Milliseconds < 5000 ? "\nЛимит данных достигнут быстро: короткий результат приблизительный." : "";
            measuredResult.Visibility = Visibility.Visible;
            speedTestStatus.Text = "Замер до Cloudflare завершён. Результат зависит от маршрута и текущей нагрузки; сохраняется до нового замера или изменения подключения.";
        }
        catch (OperationCanceledException)
        {
            if (!closing && !exitPending) speedTestStatus.Text = speedTestStopReason.Length > 0 ? speedTestStopReason : "Время замера истекло. Скорость не определена; повторите при стабильном подключении.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or System.Net.Sockets.SocketException)
        {
            if (!closing && !exitPending) speedTestStatus.Text = speedTestStopReason.Length > 0 ? speedTestStopReason :
                "Замер через TARVIS не завершён. " + (NetworkFailure.Detail(NetworkFailure.Code(error)) ??
                    "Проверьте подключение и доступность сервиса теста.") + " Прямое соединение для замера не используется.";
        }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Измерить скорость подключения", "Состояние подключения", snapshot?.Slot, "error"));
            if (!closing && !exitPending) speedTestStatus.Text = "Замер не выполнен. Подробности доступны в журнале приложения.";
        }
        finally
        {
            speedTestRuntime = null; speedTestCancellation = null;
            if (!closing) { Help(speedTestStart!, "Замер приёма и отправки через действующий TARVIS. До 512 МБ тестовых данных; можно отменить этой же кнопкой."); speedTestStart!.Content = "Измерить скорость"; speedTestProgress.IsIndeterminate = false; speedTestProgress.Visibility = Visibility.Collapsed; RefreshTrafficPresentation(); }
        }
    }
}

using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class DiagnosticReportTests
{
    [Fact] public void HistoricalResultsCannotBeAttributedToAnotherConnection()
    {
        var state = new ServiceSnapshot("vpn_ready", 0, 3, "vpn", "Ethernet", [], VpnInterfaceIndex: 12, TransportEpoch: 5);
        var previous = new ProxyCheck(3, 1000, [new("dns", "dns_failed", 20), new("vpn", "not_checked", 0)], 5);
        string report = DiagnosticReport.Build(state, previous, now: 1200);
        Assert.Contains("устарела; не подтверждает текущее состояние", report);
        Assert.Contains("DNS Windows: при предыдущей проверке: не удалось разрешить имя сайта", report);
        Assert.DoesNotContain("Предыдущая проверка", DiagnosticReport.Build(state with { Generation = 4 }, previous, now: 1200));
        Assert.DoesNotContain("Предыдущая проверка", DiagnosticReport.Build(state with { TransportEpoch = 6 }, previous, now: 1200));
    }
    [Fact] public void ReadyAdapterIsNotPresentedAsAnIndependentDnsOrTrafficCheck()
    {
        var ready = new ServiceSnapshot("vpn_ready", 0, 3, "vpn", "Ethernet", [], VpnInterfaceIndex: 12);
        string report = DiagnosticReport.Build(ready, null);
        Assert.Contains("Настройка DNS VPN: подтверждена службой", report);
        Assert.Contains("результаты отдельной проверки см. выше", report);
        Assert.Contains("прохождение трафика см. в проверке HTTPS", report);
        Assert.DoesNotContain("HTTPS подтверждён", report);
        Assert.Contains("не подтверждена", DiagnosticReport.Build(ready with { State = "disconnected" }, null));
    }
    [Fact] public void ProxyEndpointAndAuthenticationAreReportedWithoutCredentials()
    {
        var ready = new ServiceSnapshot("proxy_ready", 0, 3, "socks5", "Ethernet", [], ProxyPort: 1081, ProxyAuthentication: true);
        Assert.Contains("127.0.0.1:1081; режим socks5; вход требуется", DiagnosticReport.Build(ready, null));
        Assert.Contains("нет готового прокси", DiagnosticReport.Build(ready with { State = "error" }, null));
        Assert.Contains("нет готового прокси", DiagnosticReport.Build(ready with { ProxyPort = -1 }, null));
    }
    [Fact] public void ErrorReportDoesNotIncludeRawLogMessagesOrServerAddresses()
    {
        var failure = new ServiceSnapshot("error", 0, 3, "vpn", "Ethernet",
            [new(1, "warning", "Ошибка DNS vpn.private.example 203.0.113.17 https://example.org?token=private-test", 1), new(2, "info", "Остановка транспорта", 1)]);
        string report = DiagnosticReport.Build(failure, null);
        Assert.Contains("Подробности ошибки: журнал", report); Assert.DoesNotContain("private-test", report);
        Assert.DoesNotContain("vpn.private.example", report); Assert.DoesNotContain("203.0.113.17", report);
        Assert.DoesNotContain("Ошибка DNS", report);
    }
}

using System.ComponentModel;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class NetworkAccessDiagnostics
{
    // Contains OS interface facts only: no MAC, SSID, phone number, RAS entry,
    // server credentials, external account data or network requests.
    public static IReadOnlyList<DiagnosticFact> Collect()
    {
        var facts = new List<DiagnosticFact>();
        try
        {
            var decisions = UnderlaySelector.Inspect();
            var selected = NetworkAccessPolicy.Select(decisions);
            facts.Add(new("Выбор исходной сети", "Выбранный интерфейс", selected?.Adapter.Index.ToString() ?? "не выбран"));
            foreach (var value in decisions.OrderBy(value => value.Adapter.Index).Take(128))
            {
                var adapter = value.Adapter;
                string details = $"{NetworkAccessPolicy.Describe(value.Reason)}; тип={adapter.Type} ({adapter.InterfaceType}); " +
                    $"активен={adapter.Up}; аппаратный={adapter.Hardware}; шина={adapter.DeviceBus}; RAS={adapter.Ras}; " +
                    $"IPv4={string.Join(',', adapter.Addresses)}; DNS={string.Join(',', adapter.Dns)}; " +
                    (value.Route == null ? "маршрут по умолчанию отсутствует" : $"шлюз={value.Route.Gateway}; метрика={value.Route.Metric}");
                facts.Add(new("Выбор исходной сети", "Интерфейс " + adapter.Index, details));
            }
        }
        catch (Exception error) when (error is Win32Exception or System.Net.NetworkInformation.NetworkInformationException or IOException)
        { facts.Add(new("Выбор исходной сети", "Состояние", "Windows не предоставила полный снимок сети; код " + error.HResult)); }
        return facts;
    }
}

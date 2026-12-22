using Tarvis.Core;

namespace Tarvis.Platform;

public sealed record Underlay(uint IPv4Index, uint IPv6Index, string Dns, string Type, string AddressIdentity = "")
{
    public bool SameBinding(Underlay other) => IPv4Index == other.IPv4Index && IPv6Index == other.IPv6Index && Dns == other.Dns;
}

public static class UnderlaySelector
{
    public static string WaitingMessage()
    {
        try
        {
            var decisions = Inspect();
            var active = decisions.Where(value => value.Adapter.Up && !value.Adapter.Owned).ToArray();
            string[] reasons = active.Where(value => value.Reason is "ipv4_required" or "default_route_required" or "dns_required")
                .Select(value => NetworkAccessPolicy.Describe(value.Reason)).Distinct().ToArray();
            string message = reasons.Length > 0 ? string.Join(". ", reasons) : active.Length == 0
                ? "Нет активного подключения к провайдеру. Подключите Wi-Fi, Ethernet, USB-раздачу, модем или PPPoE"
                : "Не удалось подтвердить подключение к провайдеру. Проверьте состояние сетевого адаптера и другого VPN";
            return message + ". Подключение продолжится автоматически. Причины выбора интерфейса доступны в отчёте подключения.";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or System.Net.NetworkInformation.NetworkInformationException or IOException)
        { return "Windows не предоставила сведения об исходной сети. Повторяем определение подключения; подробности доступны в отчёте подключения."; }
    }

    public static IReadOnlyList<NetworkAccessDecision> Inspect()
    {
        var adapters = NetworkAccessNative.Adapters();
        return NetworkAccessPolicy.Evaluate(adapters, NetworkAccessNative.Routes(), NetworkAccessNative.Stack());
    }

    public static Underlay? Select()
    {
        var selected = NetworkAccessPolicy.Select(Inspect());
        if (selected == null) return null;
        var adapter = selected.Adapter;
        string identity = string.Join(',', adapter.Addresses) + ";" + selected.Route!.Gateway + ";" + string.Join(',', adapter.Dns);
        return new(adapter.Index, adapter.IPv6Index, selected.Dns!, adapter.Type, identity);
    }
}

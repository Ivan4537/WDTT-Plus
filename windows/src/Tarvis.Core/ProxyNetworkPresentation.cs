namespace Tarvis.Core;

public static class ProxyNetworkPresentation
{
    public static string Label(ProxyNetworkBinding network)
    {
        string label = network.Kind switch
        {
            "hotspot" => "Точка доступа Windows · " + network.Name,
            "shared" => "Сеть раздачи Windows · " + network.Name,
            "virtual" => "Виртуальная сеть · " + network.Name,
            _ => network.Name
        };
        if (network.Address.Length > 0) label += " · " + network.Address;
        if (network.Kind == "upstream") label += " · Источник интернета";
        if (network.State == "disconnected") label += " · Нет подключения";
        else if (network.State == "no_address") label += " · Нет адреса IPv4";
        return label;
    }

    public static bool Ready(ProxyNetworkBinding network) => network.State == "ready" && ProxyNetworking.PrivateAddress(network.Address);
    public static bool SharingDestination(ProxyNetworkBinding network) => Ready(network) && !network.HasGateway && network.Kind != "upstream";
    public static string HotspotChoice(IEnumerable<ProxyNetworkBinding> networks)
    {
        var candidates = networks.Where(value => value.Kind == "hotspot" && SharingDestination(value)).ToArray();
        return candidates.Length == 1 ? candidates[0].InterfaceId : "";
    }
    public static string ReadySharingChoice(string selected, IEnumerable<ProxyNetworkBinding> networks)
    {
        if (selected.Length == 0) return HotspotChoice(networks);
        var binding = networks.FirstOrDefault(value => value.InterfaceId.Equals(selected, StringComparison.OrdinalIgnoreCase));
        return binding != null && SharingDestination(binding) ? selected : "";
    }

    // A saved/manual selection is authoritative even when its adapter is absent.
    // Windows reports the downstream role for both integrated and USB Wi-Fi;
    // adapter names, addresses and enumeration order are not selection criteria.
    public static string PreserveOrChooseHotspot(string selected, IEnumerable<ProxyNetworkBinding> networks) =>
        selected.Length > 0 ? selected : HotspotChoice(networks);
    public static string? UnavailableHint(ProxyNetworkBinding network) => network.State switch
    {
        "disconnected" => "Адаптер есть в Windows, но сейчас не подключён. Включите хот-спот или подключите сеть, затем обновите список.",
        "no_address" => "У адаптера пока нет подходящего IPv4-адреса. После изменения общего доступа Windows может назначить его заново. Дождитесь готовности сети и обновите список.",
        _ => null
    };

    // Recommend only an unambiguous sharing destination reported by Windows.
    // Neither a familiar address nor an adapter's editable name proves its role.
    public static string InitialChoice(IReadOnlyList<ProxyNetworkBinding> networks)
    {
        var ready = networks.Where(Ready).ToArray();
        var sharing = ready.Where(value => value.Kind is "hotspot" or "shared").ToArray();
        return sharing.Length == 1 ? sharing[0].InterfaceId : ready.Length == 1 ? ready[0].InterfaceId : "";
    }

    public static string Hint(ProxyNetworkBinding? network) => network == null
        ? "Для хот-спота: включите его в параметрах Windows, затем обновите сети и выберите сеть раздачи. Для роутера: выберите общую сеть устройств и компьютера."
        : UnavailableHint(network) ?? (network.Kind == "upstream"
            ? "Это источник интернета для компьютера. Если телефон подключён к хот-споту, выберите сеть раздачи Windows."
            : "Прокси принимает подключения от устройств в сети " + network.AllowedCidr + ".");
}

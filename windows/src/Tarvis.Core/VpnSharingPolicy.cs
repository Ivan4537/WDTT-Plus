using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class VpnSharingException(string code) : ProfileEditException(VpnSharingPolicy.Message(code), code);

public static class VpnSharingPolicy
{
    public const string TunnelInterface = "7a93b42e-ae22-42ea-b23c-b46e09c15176";
    public const string MobileHotspot = "mobile-hotspot";
    // Check after an explicit source transfer, without adopting a point that
    // was restarted elsewhere during the handover.
    public static string MobileStartIssue(string state, bool hasClients, bool sharingEnabled) => state switch
    {
        "On" => "sharing_hotspot_running",
        "InTransition" => "sharing_hotspot_busy",
        "Off" when hasClients => "sharing_hotspot_busy",
        "Off" when sharingEnabled => "sharing_windows_in_use",
        "Off" => "",
        _ => "sharing_check_failed"
    };
    public static bool Mobile(StartRequest request) => Enabled(request) && (request.Options.VpnSharingInterface == MobileHotspot || MobileTarget(request.Options.VpnSharingInterface) != null);

    public static Guid? MobileTarget(string selection) =>
        selection.StartsWith(MobileHotspot + ":", StringComparison.Ordinal) &&
        Guid.TryParseExact(selection[(MobileHotspot.Length + 1)..], "D", out var id) && id != Guid.Empty && id.ToString("D") != TunnelInterface ? id : null;

    public static string SaveSelection(string selection, bool mobile) => mobile &&
        Guid.TryParseExact(selection, "D", out var id) && id != Guid.Empty && id.ToString("D") != TunnelInterface
            ? MobileHotspot + ":" + id.ToString("D") : selection;

    public static string Progress(VpnSharingSnapshot? sharing) => sharing?.State != "preparing" ? "" : sharing.Code switch
    {
        "waiting_vpn" => "Ожидаем подключения VPN…",
        "switching_hotspot" => "Переключаем хот-спот на VPN…",
        "starting_hotspot" => "Запускаем мобильный хот-спот…",
        "retrying_hotspot" => "Windows перезапустила службу раздачи. Повторяем запуск хот-спота…",
        "checking_host" => "Проверяем интернет компьютера через VPN…",
        "checking_network" => "Проверяем сеть раздачи…",
        "stopping_hotspot" => "Останавливаем раздачу VPN…",
        _ => "Настраиваем раздачу VPN…"
    };

    // A separate runtime object keeps the saved host routing policy intact.
    public static RoutingOptions MobileRouting(string configuredDns)
    {
        string dns = string.IsNullOrWhiteSpace(configuredDns) ? "1.0.0.1" : configuredDns;
        return new() { Mode = "include", Dns = dns, Rules = dns.Split(',').Select(value => value.Trim() + "/32").ToArray() };
    }

    public static bool Enabled(StartRequest request) => request.Mode == "vpn" && request.Options.VpnSharing;
    public static void Validate(StartRequest request)
    {
        if (!Enabled(request)) return;
        if (Mobile(request)) return;
        if (!Guid.TryParseExact(request.Options.VpnSharingInterface, "D", out var id) || id == Guid.Empty || id.ToString("D") == TunnelInterface)
            throw new VpnSharingException("sharing_network_required");
        if (request.Routing.Mode != "all" || request.Routing.Applications.Mode != "all")
            throw new VpnSharingException("sharing_full_routing_required");
    }
    public static void ValidateNetwork(ProxyNetworkBinding? network, bool isUnderlay, bool resumeOwnedNetwork = false)
    {
        if (network == null) throw new VpnSharingException("sharing_network_unavailable");
        if (isUnderlay || network.HasGateway || network.Kind == "upstream")
            throw new VpnSharingException("sharing_downstream_required");
        if (!ProxyNetworking.PrivateAddress(network.Address) && !(resumeOwnedNetwork && network.Address.Length == 0))
            throw new VpnSharingException("sharing_network_unavailable");
    }
    public static bool Contains(string cidr, string host)
    {
        var parts = cidr.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int prefix) || prefix is < 1 or > 32 ||
            !System.Net.IPAddress.TryParse(parts[0], out var network) || network.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("Invalid sharing subnet");
        if (!System.Net.IPAddress.TryParse(host, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        static uint Number(System.Net.IPAddress value) { var bytes = value.GetAddressBytes(); return (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3]; }
        uint mask = uint.MaxValue << (32 - prefix);
        return (Number(network) & mask) == (Number(address) & mask);
    }
    public static bool KnownCode(string? code) => code is
        "sharing_hotspot_running" or "sharing_hotspot_busy" or "sharing_hotspot_ics_restarted" or "sharing_windows_in_use" or
        "sharing_host_dns" or "sharing_tunnel_dns" or "sharing_host_route" or "sharing_host_conflict" or
        "sharing_mobile_in_use" or "sharing_mobile_dhcp" or "sharing_mobile_route" or "sharing_mobile_failed" or
        "sharing_wifi_unavailable" or "sharing_wifi_off" or "sharing_wifi_service_stopped" or "sharing_hotspot_hardware" or "sharing_hotspot_policy" or
        "sharing_network_required" or
        "sharing_full_routing_required" or
        "sharing_downstream_required" or
        "sharing_network_unavailable" or
        "sharing_other_network" or
        "sharing_windows_other_network" or
        "sharing_changed" or
        "sharing_adapter_missing" or "sharing_adapter_down" or "sharing_tunnel_missing" or
        "sharing_source_disabled" or "sharing_source_changed" or "sharing_destination_changed" or
        "sharing_address_mode_changed" or "sharing_address_changed" or "sharing_dns_changed" or "sharing_check_failed" or
        "sharing_restore_conflict" or
        "sharing_state_unconfirmed" or
        "sharing_guard_failed" or
        "sharing_windows_timeout" or
        "sharing_windows_denied" or
        "sharing_windows_failed" or
        "sharing_vpn_changed" or
        "sharing_subnet_conflict";

    public static string Message(string code) => code switch
    {
        "sharing_hotspot_running" => "Не удалось автоматически переключить работающий хот-спот на VPN. Выключите его в параметрах Windows, затем нажмите «Подключить». TARVIS запустит точку с VPN.",
        "sharing_hotspot_busy" => "Windows ещё меняет состояние хот-спота. Дождитесь завершения, затем нажмите «Подключить».",
        "sharing_windows_in_use" => "Хот-спот выключен, но в Windows остался включён общий доступ. Проверьте вкладку «Доступ» в свойствах сетевых подключений, затем подключите профиль снова.",
        "sharing_mobile_in_use" => "Хот-спот или общий доступ Windows уже используется. Выключите его и снова подключите профиль.",
        "sharing_mobile_dhcp" => "Windows не подтвердила готовность шлюза и DHCP хот-спота.",
        "sharing_hotspot_ics_restarted" => "Служба общего доступа Windows перезапустилась во время настройки хот-спота. Подключите профиль повторно.",
        "sharing_mobile_route" => "Ответы DHCP уходят через другой интерфейс. Добавьте подсеть хот-спота в исключения другого VPN и разрешите локальный DHCP.",
        "sharing_mobile_failed" => "Windows не подтвердила мобильную раздачу с адаптера TARVIS. Подробности доступны в журнале подключения.",
        "sharing_wifi_unavailable" => "Windows не обнаружила доступного Wi-Fi-адаптера для мобильного хот-спота. Подключите или включите Wi-Fi-адаптер и повторите запуск хот-спота.",
        "sharing_wifi_off" => "Wi-Fi выключен. Включите Wi-Fi в параметрах Windows и повторите запуск хот-спота.",
        "sharing_wifi_service_stopped" => "Служба автонастройки Wi-Fi Windows (WLAN) остановлена. Проверьте её состояние в Windows и повторите запуск хот-спота.",
        "sharing_hotspot_hardware" => "Windows сообщает, что оборудование для мобильного хот-спота недоступно или не поддерживает раздачу. Проверьте подключение Wi-Fi-адаптера и его драйвер.",
        "sharing_hotspot_policy" => "Мобильный хот-спот запрещён политикой администратора Windows. Проверьте ограничения системы.",
        "sharing_network_required" => "Выберите сеть, к которой подключены устройства: хот-спот Windows или отдельную локальную сеть.",
        "sharing_full_routing_required" => "Для раздачи VPN выберите «Весь IPv4 через VPN» и «Не разделять по приложениям». Сохранённые списки адресов и приложений останутся в профиле.",
        "sharing_downstream_required" => "Выбрана сеть, через которую компьютер получает интернет. Для раздачи VPN нужна сеть устройств, например хот-спот Windows.",
        "sharing_network_unavailable" => "Сеть раздачи недоступна. Включите хот-спот Windows или подключите локальную сеть, затем обновите список.",
        "sharing_other_network" => "Другая сеть ещё защищена раздачей TARVIS. Сначала верните для неё обычную раздачу в разделе «Подключение».",
        "sharing_windows_other_network" => "В Windows общий доступ включён для другой сети устройств. Выберите эту сеть в настройках раздачи VPN или проверьте настройки хот-спота Windows.",
        "sharing_changed" => "Настройки раздачи Windows изменились. Выход устройств вне VPN заблокирован. Проверьте сеть и подключите профиль снова.",
        "sharing_host_route" => "Windows не направила интернет или DNS компьютера через TARVIS. Совместное подключение остановлено.",
        "sharing_host_dns" => "После переключения ПК DNS через TARVIS не ответил. Совместное подключение остановлено.",
        "sharing_tunnel_dns" => "DNS через туннель TARVIS не ответил. Основной маршрут ПК сохранён. Проверьте доступность сервера и DNS профиля.",
        "sharing_host_conflict" => "Пока запускался хот-спот, появился другой VPN. Совместное подключение остановлено.",
        "sharing_adapter_missing" => "Адаптер выбранной сети больше не доступен. Проверьте хот-спот или подключение адаптера, затем обновите список сетей. Защита раздачи сохранена.",
        "sharing_adapter_down" => "Выбранная сеть устройств отключилась. Проверьте хот-спот или сетевой кабель, затем повторите подключение. Защита раздачи сохранена.",
        "sharing_tunnel_missing" => "Сетевой адаптер VPN больше не доступен. Повторите подключение профиля. Защита раздачи сохранена.",
        "sharing_source_disabled" => "Общий доступ к интернету выключен в Windows. Раздача VPN приостановлена; защита сохранена. Повторите подключение профиля.",
        "sharing_source_changed" => "Источником общего доступа в Windows стало другое подключение. Раздача VPN приостановлена; защита сохранена. Проверьте настройки раздачи.",
        "sharing_destination_changed" => "В Windows изменилась сеть, которой предоставлен общий доступ, или общий доступ для неё выключен. Раздача VPN приостановлена; защита сохранена.",
        "sharing_address_mode_changed" => "В сети устройств изменился способ получения IP-адреса. Прежние настройки не применены автоматически; защита раздачи сохранена. Проверьте выбранную сеть.",
        "sharing_address_changed" => "В сети устройств изменился IP-адрес или маска подсети. Прежние настройки не применены автоматически; защита раздачи сохранена. Проверьте выбранную сеть.",
        "sharing_dns_changed" => "В сети устройств изменились настройки DNS. Прежние настройки не применены автоматически; защита раздачи сохранена. Проверьте настройки сети Windows.",
        "sharing_check_failed" => "Не удалось прочитать текущее состояние раздачи Windows. Изменение настроек не подтверждено; защита сохранена. Повторите подключение или сохраните диагностику.",
        "sharing_restore_conflict" => "Состояние сети изменилось, прежние настройки не восстановлены. Защита раздачи сохранена. Можно оставить текущие настройки Windows и снять защиту в разделе «Подключение».",
        "sharing_state_unconfirmed" => "Предыдущее изменение раздачи Windows не завершено или его результат не подтверждён. Защита сохранена. Откройте раздачу VPN, чтобы выбрать способ восстановления.",
        "sharing_guard_failed" => "Не удалось настроить защиту раздачи. VPN для устройств не включён. Повторите подключение или верните обычную раздачу.",
        "sharing_windows_timeout" => "Windows не завершила настройку общего доступа вовремя. VPN на компьютере работает, но раздача не включена. Проверьте хот-спот и повторите подключение. Подробности сохранены в журнале.",
        "sharing_windows_denied" => "Windows запретила изменение общего доступа. VPN на компьютере работает, но раздача не включена. Проверьте ограничения системы; подробности сохранены в журнале.",
        "sharing_windows_failed" => "Windows не смогла переключить общий доступ на VPN. Раздача не включена; выход устройств вне VPN остаётся заблокирован. Подробности сохранены в журнале.",
        "sharing_vpn_changed" => "Windows изменила параметры VPN при настройке раздачи. Подключение остановлено. Повторите подключение или верните обычную раздачу.",
        "sharing_subnet_conflict" => "Адреса сети раздачи пересекаются с интернет-подключением компьютера или адресами VPN. Подключение остановлено. Выберите другую сеть или измените её адреса в Windows; для возврата доступна обычная раздача.",
        _ => "Не удалось настроить раздачу VPN в Windows. Проверьте хот-спот и выбранную сеть."
    };
}

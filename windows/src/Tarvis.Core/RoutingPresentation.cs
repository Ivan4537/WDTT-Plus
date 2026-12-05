using Tarvis.Protocol;

namespace Tarvis.Core;

public static class RoutingPresentation
{
    public static bool ApplicationsActive(RoutingOptions value) => value.Applications.Mode != "all";
    public static bool AddressesActive(RoutingOptions value) => value.Mode != "all" && value.Rules.Length > 0;
    public static bool Combined(RoutingOptions value) => ApplicationsActive(value) && AddressesActive(value);
    public static string Code(RoutingOptions value) => ApplicationsActive(value)
        ? "apps_" + value.Applications.Mode + (AddressesActive(value) ? "_" + value.Mode : "")
        : AddressesActive(value) ? value.Mode : "all";
    public static string Description(string code) => code switch
    {
        "apps_include_include" => "VPN для выбранных приложений к указанным адресам",
        "apps_include_exclude" => "VPN для выбранных приложений, кроме указанных адресов",
        "apps_exclude_include" => "VPN к указанным адресам, кроме выбранных приложений",
        "apps_exclude_exclude" => "Выбранные приложения и указанные адреса обходят VPN",
        "apps_include" => "VPN для выбранных приложений",
        "apps_exclude" => "Выбранные приложения обходят VPN",
        "include" => "Через VPN только указанные адреса",
        "exclude" => "Указанные адреса обходят VPN",
        _ => "Весь IPv4 через VPN"
    };
}

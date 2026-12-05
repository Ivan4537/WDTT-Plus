namespace Tarvis.Core;

public sealed record VpnDnsPreset(string Title, string? Addresses, string Description, bool Smart = false, string Key = "")
{
    public bool Custom => Addresses == null;
}

// Persist addresses, not a list index: extending the picker must never change
// a previously saved resolver or turn custom addresses into another preset.
public static class VpnDnsPresets
{
    public static IReadOnlyList<VpnDnsPreset> All { get; } = Array.AsReadOnly<VpnDnsPreset>([
        new("DNS сервера", "", "Использовать DNS из конфигурации VPN-сервера.", Key: "profile"),
        new("Cloudflare", "1.1.1.1,1.0.0.1", "Обычный DNS без фильтрации содержимого.", Key: "cloudflare"),
        new("Google DNS", "8.8.8.8,8.8.4.4", "Обычный публичный DNS без фильтрации содержимого.", Key: "google"),
        new("Quad9", "9.9.9.9,149.112.112.112", "Блокирует известные вредоносные домены.", Key: "quad9"),
        new("AdGuard DNS", "94.140.14.14,94.140.15.15", "Блокирует рекламу, трекеры и фишинговые домены.", Key: "adguard"),
        new("Xbox DNS · Smart DNS", "111.88.96.54,111.88.96.55", "Сторонний DNS для Xbox Live. Доступ к другим сервисам ограничен провайдером.", true, Key: "xbox"),
        new("Comss.one DNS · Smart DNS", "83.220.169.155,212.109.195.93", "Сторонний Smart DNS для ИИ-сервисов с фильтрацией. Работа сервисов зависит от DNS-провайдера.", true, Key: "comss"),
        new("Свои IPv4", null, "Укажите от одного до четырёх DNS-адресов IPv4 через запятую. Домены и адреса DoH/DoT здесь не поддерживаются.", Key: "custom")
    ]);

    public static VpnDnsPreset ForSaved(string addresses) => All.FirstOrDefault(x => x.Addresses == addresses) ?? All.Single(x => x.Custom);
    public static string Value(VpnDnsPreset preset, string custom) => preset.Addresses ?? custom.Trim();
}

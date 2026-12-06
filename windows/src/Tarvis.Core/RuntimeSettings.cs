using System.Text;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class RuntimeSettings
{
    public static void Validate(RuntimeOptions value, bool requireProxyAuthentication = true)
    {
        if (value.Experiment is not ("auto" or "standard" or "uplink") ||
            value.CaptchaMode is not ("auto" or "wv" or "rjs") ||
            value.Fingerprint is not ("firefox" or "chrome" or "safari" or "ios" or "android"))
            throw new ArgumentException("Invalid transport option");
        if (!ValidCredential(value.ProxyUsername) || !ValidCredential(value.ProxyPassword) || value.ProxyUsername.Contains(':') ||
            requireProxyAuthentication && value.ProxyAuthentication && (value.ProxyUsername.Length == 0 || value.ProxyPassword.Length == 0))
            throw new ArgumentException("Invalid proxy credentials");
        if (value.ProxyAccess is not ("device" or "lan" or "both") || value.ProxyInterface.Length > 36 ||
            value.ProxyInterface.Length > 0 && !Guid.TryParseExact(value.ProxyInterface, "D", out _))
            throw new ArgumentException("Invalid proxy network access");
        if (value.VpnSharingInterface.Length > 0 && value.VpnSharingInterface != VpnSharingPolicy.MobileHotspot && VpnSharingPolicy.MobileTarget(value.VpnSharingInterface) == null && (!Guid.TryParseExact(value.VpnSharingInterface, "D", out var sharing) || sharing == Guid.Empty))
            throw new ArgumentException("Invalid VPN sharing interface");
    }
    private static bool ValidCredential(string value) => Encoding.UTF8.GetByteCount(value) <= 255 && !value.Any(char.IsControl);

    public static StartRequest CreateStart(ProfileStore store, int slot)
        => Create(store, slot, managedAllowed: false);
    internal static StartRequest CreateManagedStart(ProfileStore store, int slot)
        => Create(store, slot, managedAllowed: true);
    private static StartRequest Create(ProfileStore store, int slot, bool managedAllowed)
    {
        store.Validate();
        if (slot is < 0 or > 2) throw new ProfileEditException("Выберите профиль 1, 2 или 3.");
        var profile = ProfileEdits.Clone(store).Profiles[slot];
        if (profile.Managed && !managedAllowed) throw new ProfileEditException("Перед запуском управляемого профиля требуется проверка доступа.");
        if (!profile.Options.ProxyAuthentication) { profile.Options.ProxyUsername = ""; profile.Options.ProxyPassword = ""; }
        var result = new StartRequest { Slot = slot, Connection = profile.Connection, DeviceId = store.DeviceId,
            Workers = profile.Workers, Mode = profile.Mode, ProxyPort = profile.ProxyPort, StreamOnly = profile.StreamOnly,
            Sni = profile.Sni, Options = profile.Options, Routing = RoutingRules.Active(profile.Routing),
            TrustedNetworks = profile.TrustedNetworks, ManagedProfile = profile.Managed,
            VkTeams = profile.VkTeams, TeamsProfileId = profile.TeamsProfileId,
            VkAuthorized = profile.VkAuthorized, VkAccountScope = profile.VkAuthorized ? VkAccountPolicy.Scope(store, slot) : "" };
        StartValidation.Validate(result);
        return result;
    }
}

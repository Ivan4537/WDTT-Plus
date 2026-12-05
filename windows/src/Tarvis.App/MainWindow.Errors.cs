using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private void ShowProfileFailure(ProfileEditException error)
    {
        if (notification != null) notification.Severity = InfoBarSeverity.Warning;
        var profile = profiles.Profiles[profiles.SelectedSlot];
        notice.Text = ManagedProfiles.Redaction(profile).Clean(error.Message);
        if (ConnectionCorrections.Profile(error.Code, profile.Managed) is { } correction)
            SetCorrection(correction, profiles.SelectedSlot);
    }

    private void SetCorrection(ConnectionCorrection correction, int slot)
    {
        if (notification == null) return;
        string binding = profiles.Profiles[slot].Binding;
        string explanation = notice.Text;
        var severity = notification.Severity;
        notification.ActionButton = Button(correction.Label, async () =>
        {
            if (profiles.SelectedSlot != slot) await SelectSlotAsync(slot);
            if (profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != binding) return;
            if (correction.Section == "captcha") { await OpenCaptchaAsync(); return; }
            if (correction.Section == "proxy_firewall") { await ShowProxyFirewallAsync(); return; }
            if (correction.Section == "windows_hotspot") { await OpenHotspotSettingsAsync(); return; }
            if (correction.Section == "windows_connections")
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-status")))
                    throw new ProfileEditException("Windows не открыла настройки сети. Откройте их через меню «Пуск».");
                return;
            }
            NavigateTo(correction.Section);
            notice.Text = explanation; notification.Severity = severity;
            FrameworkElement? field = correction.Field switch
            {
                "host" => host, "password" => password, "hashes" => hashes, "import" => import, "dtls" => dtls, "vkMode" => vkMode,
                "workers" => workers, "mode" => mode, "sni" => sni, "proxyAuth" => proxyAuth,
                "routingDns" => routingDns, "routingRules" => routingRules, "trustedSsids" => trustedSsidSearch,
                "sharingNetwork" => vpnSharingNetwork, "sharingStatus" => vpnSharingStatus,
                "managedHashes" => managedHashesCard, "proxySettings" => proxySettings?.Visibility == Visibility.Visible ? proxySettings : mode, _ => null
            };
            if (field == null) return;
            await RevealTargetAsync(field, focus: true);
        }, "Перейти к месту исправления для профиля, к которому относится сообщение. Данные не меняются автоматически.");
    }

    private static bool RevealField(UIElement node, UIElement field)
    {
        if (ReferenceEquals(node, field)) return true;
        IEnumerable<UIElement> children = node switch
        {
            Panel p => p.Children, Border { Child: { } child } => [child],
            ContentControl { Content: UIElement content } => [content], _ => []
        };
        bool found = children.Any(child => RevealField(child, field));
        if (found && node is Expander expander) expander.IsExpanded = true;
        return found;
    }
}

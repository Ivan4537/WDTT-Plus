using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Service;

// Owned by one child generation. A late reply from an earlier network must
// never mark the current network ready.
internal sealed class VpnRebind
{
    private long sequence;
    private string? expected;
    public bool Supported { get; set; }
    public bool Pending => expected != null;

    // A rebind may overtake the first queued activation. Active sharing,
    // a user change or a failed lease must never trigger another start.
    public static bool ResumeSharing(StartRequest? request, VpnSharingSnapshot? sharing, VpnSharingSnapshot? mobile = null)
    {
        if (request == null || !VpnSharingPolicy.Enabled(request)) return false;
        if (VpnSharingPolicy.Mobile(request))
            return !request.Options.MobileUseHostVpn && mobile is { State: "preparing", Code: "waiting_vpn" };
        return sharing is { State: "paused" or "preparing" } && Guid.TryParse(request.Options.VpnSharingInterface, out var id) &&
            Guid.TryParse(sharing.InterfaceId, out var owner) && id == owner;
    }

    public string Begin(uint ipv4, uint ipv6, string dns)
    {
        long id = ++sequence;
        expected = FormattableString.Invariant($"VPN_REBOUND_V1|{id}");
        return FormattableString.Invariant($"VPN_REBIND_V1|{id}|{ipv4}|{ipv6}|{dns}");
    }

    public bool Confirm(string line)
    {
        if (expected == null || line != expected) return false;
        expected = null;
        return true;
    }
}

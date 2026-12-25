using Tarvis.Core;

namespace Tarvis.Platform;

// Describe only observed differences, without guessing who changed Windows.
public static class SharingChange
{
    public static bool Overlaps(SharingAddress downstream, IEnumerable<string> reserved) =>
        downstream.Addresses.Any(ip => reserved.Any(host =>
            VpnSharingPolicy.Contains(FormattableString.Invariant($"{ip.Address}/{ip.Prefix}"), host)));

    public static string? Reason(Guid tunnel, Guid network, SharingObservation expected, SharingObservation? current,
        bool networkPresent, bool networkUp, bool tunnelPresent, bool ready)
    {
        if (!networkPresent) return "sharing_adapter_missing";
        if (!networkUp) return "sharing_adapter_down";
        if (ready && !tunnelPresent) return "sharing_tunnel_missing";
        if (current == null) return "sharing_check_failed";
        var beforeSource = expected.Roles.Where(value => value.Role == 0).Select(value => value.Id).Order().ToArray();
        var source = current.Roles.Where(value => value.Role == 0).Select(value => value.Id).Order().ToArray();
        if (!source.SequenceEqual(beforeSource))
            return source.Length == 0 ? "sharing_source_disabled" : "sharing_source_changed";
        if (!current.Roles.Where(value => value.Role == 1).OrderBy(value => value.Id)
            .SequenceEqual(expected.Roles.Where(value => value.Role == 1).OrderBy(value => value.Id)))
            return "sharing_destination_changed";
        if (current.Address.Dhcp != expected.Address.Dhcp) return "sharing_address_mode_changed";
        if (!current.Address.Dhcp && !current.Address.Addresses.SequenceEqual(expected.Address.Addresses)) return "sharing_address_changed";
        if (!current.Address.Dns.SequenceEqual(expected.Address.Dns)) return "sharing_dns_changed";
        if (ready && (!current.Roles.Contains(new(tunnel, 0)) || !current.Roles.Contains(new(network, 1)))) return "sharing_changed";
        return null;
    }
}

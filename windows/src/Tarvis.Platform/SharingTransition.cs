using System.Diagnostics;
using Tarvis.Core;

namespace Tarvis.Platform;

public sealed record SharingRole(Guid Id, int Role);
public sealed record SharingObservation(SharingRole[] Roles, SharingAddress Address)
{
    internal string[] InitialSubnets(Guid selected, ProxyNetworkBinding binding, bool isUnderlay)
    {
        VpnSharingPolicy.ValidateNetwork(binding, isUnderlay);
        if (Roles.Any(value => value.Id != selected && value.Role == 1))
            throw new VpnSharingException("sharing_windows_other_network");
        if (Roles.Contains(new SharingRole(selected, 0)))
            throw new VpnSharingException("sharing_downstream_required");
        // Между перечислением адаптеров и чтением IPv4 Windows может сменить адрес хот-спота.
        // Журнал и защитные фильтры должны описывать один и тот же действующий адрес.
        if (!Address.Addresses.Any(ip => ip.Address == binding.Address && ip.Prefix is >= 8 and <= 30 &&
            ProxyNetworking.RestrictedCidr(ip.Address, ip.Prefix) == binding.AllowedCidr))
            throw new VpnSharingException("sharing_network_unavailable");
        return PrivateSubnets(Address);
    }

    internal static string[] PrivateSubnets(SharingAddress address) => address.Addresses
        .Where(ip => ProxyNetworking.PrivateAddress(ip.Address) && ip.Prefix is >= 8 and <= 30)
        .Select(ip => ProxyNetworking.RestrictedCidr(ip.Address, ip.Prefix)).Distinct().ToArray();
}

public static class SharingTransition
{
    public static bool CanRetryPublicInSta(int error, bool timedOut, int? role,
        SharingRole[] before, SharingRole[] after, SharingAddress addressBefore, SharingAddress addressAfter)
        => error == unchecked((int)0x80040201) && !timedOut && role == 0 &&
            UnchangedAfterCall(before, after, addressBefore, addressAfter);

    internal static bool UnchangedAfterCall(SharingRole[] before, SharingRole[] after, SharingAddress addressBefore, SharingAddress addressAfter) =>
        before.OrderBy(value => value.Id).SequenceEqual(after.OrderBy(value => value.Id)) && addressBefore.Same(addressAfter) &&
        addressBefore.Addresses.SequenceEqual(addressAfter.Addresses);

    // Changing an existing public ICS role directly can fail with
    // EVENT_E_ALL_SUBSCRIBERS_FAILED after Windows has partially changed it.
    // The caller keeps its forwarding guard active and journals each step.
    public static async Task SwitchPublicAsync(Guid target, Guid downstream, Func<SharingRole[]> readRoles, Func<Guid, int?, Task> setRole)
    {
        if (target == Guid.Empty || downstream == Guid.Empty || target == downstream) throw new ArgumentException("Distinct sharing interfaces required");
        var roles = readRoles();
        if (roles.Any(value => value.Role == 1 && value.Id != downstream)) throw new VpnSharingException("sharing_windows_other_network");
        // A private role left behind by the previous source also prevents a
        // new public role from being enabled. Detach only our chosen network.
        if (!roles.Contains(new SharingRole(target, 0)) && roles.Contains(new SharingRole(downstream, 1)))
            await setRole(downstream, null).ConfigureAwait(false);
        foreach (var previous in roles.Where(value => value.Role == 0 && value.Id != target))
            await setRole(previous.Id, null).ConfigureAwait(false);
        await setRole(target, 0).ConfigureAwait(false);
    }

    // Observe only. A transient result never authorizes another write or
    // overwriting changes made by another application.
    public static Task<SharingObservation> WaitAsync(SharingRole[] expected, Guid? temporarilyDetached,
        Func<SharingRole[]> readRoles, Func<SharingAddress> readAddress, TimeSpan? timeout = null, TimeSpan? interval = null) =>
        WaitAsync(expected, temporarilyDetached, readRoles, readAddress, false, timeout, interval);

    internal static async Task<SharingObservation> WaitAsync(SharingRole[] expected, Guid? temporarilyDetached,
        Func<SharingRole[]> readRoles, Func<SharingAddress> readAddress, bool requireDownstreamAddress,
        TimeSpan? timeout = null, TimeSpan? interval = null)
    {
        var deadline = timeout ?? TimeSpan.FromSeconds(requireDownstreamAddress ? 15 : 5);
        var pause = interval ?? TimeSpan.FromMilliseconds(100);
        var watch = Stopwatch.StartNew();
        SharingObservation? previous = null;
        int stable = 0;
        Exception? last = null;
        while (watch.Elapsed < deadline)
        {
            var actual = readRoles().OrderBy(value => value.Id).ToArray();
            var wanted = expected.OrderBy(value => value.Id).ToArray();
            if (!actual.SequenceEqual(wanted) && !(temporarilyDetached is { } id && actual.SequenceEqual(wanted.Where(value => value.Id != id))))
                throw new VpnSharingException("sharing_restore_conflict");
            try
            {
                var current = new SharingObservation(actual, readAddress());
                if (previous != null && current.Roles.SequenceEqual(previous.Roles) && current.Address.Same(previous.Address) &&
                    current.Address.Addresses.SequenceEqual(previous.Address.Addresses)) stable++;
                else stable = 1;
                previous = current;
                if (stable >= 3 && (!requireDownstreamAddress || current.Address.Addresses.Any(ip =>
                    ip.Prefix is >= 8 and <= 30 && ProxyNetworking.PrivateAddress(ip.Address)))) return current;
            }
            catch (IOException error) { previous = null; stable = 0; last = error; }
            await Task.Delay(pause).ConfigureAwait(false);
        }
        throw new IOException("Windows sharing configuration did not settle", last);
    }
}

namespace Tarvis.Core;

// Called under the machine setting's lock. A short-lived preparation hold and
// a live VPN hold can overlap without restoring the setting between them.
public sealed class HotspotPowerOwners(HotspotTimeoutLease policy, Func<long> now)
{
    private readonly Dictionary<Guid, long?> owners = [];
    public void Acquire(Guid owner, TimeSpan? lifetime = null)
    {
        if (owner == Guid.Empty || lifetime is { TotalMilliseconds: <= 0 }) throw new ArgumentException();
        Expire();
        bool first = owners.Count == 0;
        owners[owner] = lifetime is { } value ? checked(now() + (long)value.TotalMilliseconds) : null;
        if (first) policy.Begin();
    }
    public void Release(Guid owner)
    {
        owners.Remove(owner);
        if (owners.Count == 0) policy.Restore();
    }
    public void Expire()
    {
        bool hadOwners = owners.Count > 0;
        long time = now();
        foreach (var owner in owners.Where(value => value.Value is { } deadline && deadline <= time).Select(value => value.Key).ToArray())
            owners.Remove(owner);
        if (hadOwners && owners.Count == 0) policy.Restore();
    }
}

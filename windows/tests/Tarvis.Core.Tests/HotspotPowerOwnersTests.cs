using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HotspotPowerOwnersTests
{
    [Fact]
    public void Preparation_and_vpn_overlap_without_reenabling_power_saving()
    {
        bool enabled = true;
        int writes = 0;
        var policy = new HotspotTimeoutLease(() => enabled, value => { enabled = value; writes++; }, _ => { });
        long time = 0;
        var owners = new HotspotPowerOwners(policy, () => time);
        Guid preparation = Guid.NewGuid(), vpn = Guid.NewGuid();
        owners.Acquire(preparation, TimeSpan.FromSeconds(90));
        owners.Acquire(preparation, TimeSpan.FromSeconds(90));
        owners.Acquire(vpn);
        owners.Release(preparation);
        time = 100000; owners.Expire();
        Assert.False(enabled); Assert.Equal(1, writes);
        owners.Release(vpn);
        Assert.True(enabled); Assert.Equal(2, writes);
    }
    [Fact]
    public void Killed_ui_expires_but_a_renewed_hold_remains()
    {
        bool enabled = true;
        var policy = new HotspotTimeoutLease(() => enabled, value => enabled = value, _ => { });
        long time = 0;
        var owners = new HotspotPowerOwners(policy, () => time);
        var ui = Guid.NewGuid();
        owners.Acquire(ui, TimeSpan.FromSeconds(90));
        time = 50000; owners.Acquire(ui, TimeSpan.FromSeconds(90));
        time = 90000; owners.Expire(); Assert.False(enabled);
        time = 140000; owners.Expire(); Assert.True(enabled); Assert.False(policy.Pending);
    }
    [Fact]
    public void Heartbeats_preserve_manual_changes_and_another_accounts_hold()
    {
        bool enabled = true;
        int writes = 0;
        var policy = new HotspotTimeoutLease(() => enabled, value => { enabled = value; writes++; }, _ => { });
        var owners = new HotspotPowerOwners(policy, () => 0);
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        owners.Acquire(first); owners.Acquire(second);
        enabled = true; policy.Observe(); enabled = false;
        owners.Acquire(first); owners.Release(first); owners.Release(second);
        Assert.False(enabled); Assert.Equal(1, writes); Assert.Equal("changed", policy.State);
    }
}

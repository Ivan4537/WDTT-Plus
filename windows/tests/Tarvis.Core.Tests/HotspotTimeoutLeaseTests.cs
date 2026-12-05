using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HotspotTimeoutLeaseTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Restores_original_setting_and_records_intent_before_mutation(bool original)
    {
        bool current = original, journal = false;
        int writes = 0;
        var policy = new HotspotTimeoutLease(() => current, enabled =>
        { Assert.True(journal); current = enabled; writes++; }, value => journal = value);
        policy.Begin();
        Assert.False(current);
        Assert.Equal(original, journal);
        policy.Restore();
        Assert.Equal(original, current);
        Assert.False(journal);
        Assert.Equal(original ? 2 : 0, writes);
    }
    [Fact]
    public void Unsupported_API_does_not_block_sharing_or_write_a_journal()
    {
        var policy = new HotspotTimeoutLease(() => throw new IOException(), _ => Assert.Fail(), _ => Assert.Fail());
        policy.Begin();
        Assert.Equal("unavailable", policy.State);
        Assert.False(policy.Pending);
    }
    [Fact]
    public void Cannot_change_setting_without_durable_restoration_intent()
    {
        var policy = new HotspotTimeoutLease(() => true, _ => Assert.Fail(), _ => throw new IOException());
        policy.Begin();
        Assert.Equal("unavailable", policy.State);
        Assert.False(policy.Pending);
    }
    [Fact]
    public void Ambiguous_timeout_after_applying_change_restores_original_value()
    {
        bool current = true, journal = false;
        var policy = new HotspotTimeoutLease(() => current, enabled =>
        { current = enabled; if (!enabled) throw new IOException(); }, value => journal = value);
        policy.Begin();
        Assert.True(current);
        Assert.False(journal);
        Assert.Equal("unavailable", policy.State);
    }
    [Fact]
    public void Failed_restore_retains_intent_and_can_recover_after_service_restart()
    {
        bool current = true, fail = false, journal = false;
        void Write(bool enabled) { if (fail) throw new IOException(); current = enabled; }
        var policy = new HotspotTimeoutLease(() => current, Write, value => journal = value);
        policy.Begin(); fail = true;
        policy.Restore();
        Assert.True(journal); Assert.False(current);
        Assert.Equal("restore_failed", policy.State);
        fail = false;
        var restarted = new HotspotTimeoutLease(() => current, Write, value => journal = value);
        restarted.Load(journal); restarted.Restore();
        Assert.True(current); Assert.False(journal);
        Assert.Equal("restored", restarted.State);
    }
    [Fact]
    public void Observed_external_change_is_preserved_including_later_user_disable()
    {
        bool current = true, journal = false;
        int writes = 0;
        var policy = new HotspotTimeoutLease(() => current, enabled => { current = enabled; writes++; }, value => journal = value);
        policy.Begin(); current = true; policy.Observe();
        Assert.Equal("changed", policy.State); Assert.False(journal);
        current = false; policy.Restore();
        Assert.False(current); Assert.Equal(1, writes);
    }
    [Fact]
    public void Failed_observation_retains_restoration_intent_without_repeated_changes()
    {
        bool current = true, fail = false;
        int writes = 0;
        var policy = new HotspotTimeoutLease(() => fail ? throw new IOException() : current,
            enabled => { current = enabled; writes++; }, _ => { });
        policy.Begin(); fail = true; policy.Observe(); policy.Observe();
        Assert.Equal("unconfirmed", policy.State); Assert.True(policy.Pending); Assert.Equal(1, writes);
        fail = false; policy.Restore(); Assert.True(current);
    }
}

using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HotspotOwnershipTests
{
    [Fact]
    public void An_existing_hotspot_or_a_new_app_session_is_never_owned()
    {
        var lifetime = new HotspotOwnership();
        lifetime.Observe("On", "configuration");
        Assert.False(lifetime.RequestStop(1));
        Assert.False(lifetime.Owned);
    }
    [Fact]
    public void Only_the_starting_profile_can_request_stop_and_reenabling_cancels_it()
    {
        var lifetime = new HotspotOwnership();
        lifetime.Started(1, "configuration");
        Assert.False(lifetime.RequestStop(2));
        Assert.True(lifetime.RequestStop(1));
        lifetime.KeepRunning(2);
        Assert.True(lifetime.StopRequested);
        lifetime.KeepRunning(1);
        Assert.False(lifetime.StopRequested);
        Assert.True(lifetime.Owned);
    }
    [Theory]
    [InlineData("Off", "configuration")]
    [InlineData("InTransition", "configuration")]
    [InlineData("On", "changed")]
    [InlineData("Unknown", "configuration")]
    public void Windows_changes_relinquish_ownership_even_if_the_original_state_returns(string state, string identity)
    {
        var lifetime = new HotspotOwnership();
        lifetime.Started(1, "configuration");
        lifetime.RequestStop(1);
        lifetime.Observe(state, identity);
        lifetime.Observe("On", "configuration");
        Assert.False(lifetime.Owned);
        Assert.False(lifetime.StopRequested);
    }
}

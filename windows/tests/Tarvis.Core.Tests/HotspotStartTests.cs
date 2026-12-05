using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HotspotStartTests
{
    [Theory]
    [InlineData("Off", 42, 43, false, false, 25, HotspotRecovery.Retry)]
    [InlineData("Off", 42, 43, false, false, 20, HotspotRecovery.Retry)]
    [InlineData("On", 42, 43, false, false, 25, HotspotRecovery.Wait)]
    [InlineData("InTransition", 42, 43, false, false, 25, HotspotRecovery.Wait)]
    [InlineData("Off", 42, 0, false, false, 25, HotspotRecovery.Wait)]
    [InlineData("Off", 0, 43, false, false, 25, HotspotRecovery.Wait)]
    [InlineData("Off", 42, 42, false, false, 25, HotspotRecovery.Wait)]
    [InlineData("Off", 42, 43, true, false, 25, HotspotRecovery.Failed)]
    [InlineData("Off", 42, 43, false, true, 25, HotspotRecovery.Failed)]
    [InlineData("Off", 42, 43, false, false, 19, HotspotRecovery.Failed)]
    public void Only_a_confirmed_restart_can_retry_an_unbound_start(string state, uint originalProcess, uint runningProcess,
        bool hasBinding, bool alreadyRetried, int seconds, HotspotRecovery expected)
        => Assert.Equal(expected, HotspotStart.AfterIcsRestart(state, originalProcess, runningProcess,
            hasBinding, alreadyRetried, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public async Task Cancellation_during_settling_does_not_send_another_start()
    {
        using var stop = new CancellationTokenSource();
        int calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HotspotStart.RunAsync(() => "Off", () =>
        {
            calls++;
            stop.Cancel();
            return Task.FromResult("Success");
        }, cancellationToken: stop.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Existing_hotspot_is_not_started_or_claimed()
    {
        var value = await HotspotStart.RunAsync(() => "On", () => throw new InvalidOperationException());
        Assert.Equal("On", value.State); Assert.False(value.StartedByUs);
    }
    [Fact]
    public async Task Existing_transition_is_not_restarted()
    {
        var value = await HotspotStart.RunAsync(() => "InTransition", () => throw new InvalidOperationException(), TimeSpan.Zero);
        Assert.Equal("OperationInProgress", value.Status); Assert.False(value.StartedByUs);
    }
    [Theory]
    [InlineData("Success", true)]
    [InlineData("OperationInProgress", false)]
    [InlineData("AlreadyOn", false)]
    public async Task A_delayed_success_is_observed_without_a_second_start(string status, bool owned)
    {
        var states = new Queue<string>(["Off", "InTransition", "InTransition", "On"]);
        int calls = 0;
        var value = await HotspotStart.RunAsync(() => states.Dequeue(), () => { calls++; return Task.FromResult(status); },
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal(1, calls); Assert.Equal("On", value.State); Assert.Equal(owned, value.StartedByUs);
    }
    [Fact]
    public async Task A_failed_reply_does_not_hide_a_hotspot_started_elsewhere_or_claim_it()
    {
        var states = new Queue<string>(["Off", "On"]);
        var value = await HotspotStart.RunAsync(() => states.Dequeue(), () => Task.FromResult("Unknown"), stableFor: TimeSpan.Zero);
        Assert.Equal("On", value.State); Assert.False(value.StartedByUs);
    }
    [Theory]
    [InlineData("Success")]
    [InlineData("OperationInProgress")]
    [InlineData("Unknown")]
    public async Task Off_after_a_reply_is_not_published_as_ready_or_retried(string status)
    {
        int calls = 0;
        var value = await HotspotStart.RunAsync(() => "Off", () => { calls++; return Task.FromResult(status); }, TimeSpan.Zero);
        Assert.Equal(1, calls); Assert.Equal("Off", value.State); Assert.False(value.StartedByUs);
    }
    [Theory]
    [InlineData("WiFiDeviceOff", "Wi-Fi выключен")]
    [InlineData("NetworkLimitedConnectivity", "источника хот-спота")]
    [InlineData("RadioRestriction", "диапазоне Wi-Fi")]
    [InlineData("Unknown", "параметрах Windows")]
    public void Failure_reason_has_a_specific_safe_message_with_fallback(string status, string expected) =>
        Assert.Contains(expected, HotspotStart.FailureMessage(status, "Off"));

    [Fact]
    public async Task Unknown_during_transition_waits_for_actual_readiness_without_retry_or_claim()
    {
        var states = new Queue<string>(["Off", "InTransition", "Off", "On"]);
        int calls = 0;
        var value = await HotspotStart.RunAsync(() => states.Dequeue(), () => { calls++; return Task.FromResult("Unknown"); },
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal(1, calls); Assert.Equal("On", value.State); Assert.False(value.StartedByUs);
    }
    [Fact]
    public async Task An_existing_transition_can_finish_without_starting_or_claiming_it()
    {
        var states = new Queue<string>(["InTransition", "InTransition", "On"]);
        var value = await HotspotStart.RunAsync(() => states.Dequeue(), () => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal("On", value.State); Assert.False(value.StartedByUs);
    }
    [Fact]
    public async Task Unknown_off_waits_past_the_old_grace_period_without_restarting_windows()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int calls = 0;
        var value = await HotspotStart.RunAsync(() => watch.Elapsed < TimeSpan.FromMilliseconds(3200) ? "Off" : "On",
            () => { calls++; return Task.FromResult("Unknown"); }, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50), TimeSpan.Zero);
        Assert.Equal("On", value.State); Assert.Equal(1, calls); Assert.False(value.StartedByUs);
    }
    [Fact]
    public async Task Brief_on_then_off_is_not_reported_as_a_success()
    {
        int reads = 0;
        var value = await HotspotStart.RunAsync(() => ++reads == 2 ? "On" : "Off", () => Task.FromResult("Success"),
            TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(10));
        Assert.Equal("Off", value.State); Assert.False(value.StartedByUs);
    }
    [Fact]
    public async Task A_stable_success_keeps_ownership_and_emits_state_changes_only()
    {
        bool requested = false;
        var changes = new List<string>();
        var value = await HotspotStart.RunAsync(() => requested ? "On" : "Off", () => { requested = true; return Task.FromResult("Success"); },
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(10), changes.Add);
        Assert.Equal("On", value.State); Assert.True(value.StartedByUs); Assert.Equal(["On"], changes);
    }
    [Fact]
    public async Task An_unstable_on_at_deadline_is_not_claimed_or_reported_as_ready()
    {
        int reads = 0;
        var value = await HotspotStart.RunAsync(() => ++reads == 1 ? "Off" : "On", () => Task.FromResult("Success"), TimeSpan.Zero);
        Assert.Equal("InTransition", value.State); Assert.False(value.StartedByUs);
    }

    [Theory]
    [InlineData("Success")]
    [InlineData("Unknown")]
    public async Task Stop_observes_delayed_off_and_sends_only_one_command(string status)
    {
        var states = new Queue<string>(["On", "InTransition", "InTransition", "Off"]);
        int calls = 0;
        var value = await HotspotStop.RunAsync(() => states.Dequeue(), () => { calls++; return Task.FromResult(status); },
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal("Off", value.State); Assert.Equal(1, calls);
    }
    [Fact]
    public async Task Stop_during_an_existing_transition_waits_without_sending_a_conflicting_command()
    {
        var states = new Queue<string>(["InTransition", "InTransition", "Off"]);
        var value = await HotspotStop.RunAsync(() => states.Dequeue(), () => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal("Off", value.State);
    }
    [Fact]
    public async Task Stop_waits_for_a_late_start_then_stops_it_once()
    {
        bool stopped = false;
        int calls = 0, reads = 0;
        var value = await HotspotStop.RunAsync(() => stopped ? "Off" : ++reads < 3 ? "InTransition" : "On",
            () => { calls++; stopped = true; return Task.FromResult("Success"); },
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Assert.Equal("Off", value.State); Assert.Equal(1, calls);
    }
    [Fact]
    public async Task Stop_does_not_publish_a_brief_off_followed_by_on_as_complete()
    {
        int reads = 0;
        var value = await HotspotStop.RunAsync(() => ++reads == 2 ? "Off" : "On", () => Task.FromResult("Success"),
            TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(10));
        Assert.Equal("On", value.State);
    }
}

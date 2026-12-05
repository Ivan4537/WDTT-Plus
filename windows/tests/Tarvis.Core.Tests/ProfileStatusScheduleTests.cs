using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ProfileStatusScheduleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    [Fact]
    public void OrdinaryProfilesNeverPollAndBindingsHaveIndependentBudgets()
    {
        var schedule = new ProfileStatusSchedule(); var p = new Profile();
        Assert.False(schedule.TryBegin(p, true)); p.Managed = true; p.Binding = new string('b', 32);
        Assert.True(schedule.TryBegin(p, true)); Assert.False(schedule.TryBegin(p, true));
        p.Binding = new string('c', 32); Assert.True(schedule.TryBegin(p, true));
    }
    [Fact]
    public void InteractionAndTimerRespectTheirIntervalsAndManualChecksDelayPolling()
    {
        var clock = new Clock(); var schedule = new ProfileStatusSchedule(clock);
        var p = new Profile { Managed = true, Binding = new string('b', 32) };
        Assert.True(schedule.TryBegin(p, false)); clock.Now += TimeSpan.FromSeconds(59);
        Assert.False(schedule.TryBegin(p, true)); clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(schedule.TryBegin(p, true)); clock.Now += TimeSpan.FromMinutes(4);
        Assert.False(schedule.TryBegin(p, false)); clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(schedule.TryBegin(p, false)); clock.Now += TimeSpan.FromMinutes(5); schedule.Observed(p);
        Assert.False(schedule.TryBegin(p, true)); Assert.False(schedule.TryBegin(p, false));
    }
}

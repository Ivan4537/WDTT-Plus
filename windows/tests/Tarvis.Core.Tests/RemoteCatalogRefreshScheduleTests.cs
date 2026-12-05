using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class RemoteCatalogRefreshScheduleTests
{
    [Fact] public void OfflineStartupRecoversAndReturnsToNormalInterval()
    {
        var schedule = new RemoteCatalogRefreshSchedule(); var now = DateTimeOffset.UnixEpoch;
        foreach (int delay in new[] { 30, 60, 120, 300, 300 })
        {
            Assert.True(schedule.TryBegin(now));
            Assert.False(schedule.TryBegin(now, force: true));
            schedule.Complete(now, success: false);
            Assert.False(schedule.TryBegin(now.AddSeconds(delay - 1)));
            now = now.AddSeconds(delay);
        }
        Assert.True(schedule.TryBegin(now)); schedule.Complete(now, success: true);
        Assert.False(schedule.TryBegin(now.AddSeconds(299)));
        Assert.True(schedule.TryBegin(now.AddSeconds(300)));
    }
    [Fact] public void ExplicitRefreshCanRetryWithoutWaitingButNeverOverlaps()
    {
        var schedule = new RemoteCatalogRefreshSchedule(); var now = DateTimeOffset.UnixEpoch;
        Assert.True(schedule.TryBegin(now)); schedule.Complete(now, success: false);
        Assert.True(schedule.TryBegin(now, force: true));
        Assert.False(schedule.TryBegin(now.AddHours(1), force: true));
        schedule.Complete(now, success: true);
        Assert.False(schedule.TryBegin(now.AddSeconds(30)));
    }
}

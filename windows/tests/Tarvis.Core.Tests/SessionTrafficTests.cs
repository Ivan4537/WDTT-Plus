using System.Globalization;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class SessionTrafficTests
{
    [Theory]
    [InlineData("0", "0 бит/с")]
    [InlineData("999", "999 бит/с")]
    [InlineData("1000", "1 Кбит/с")]
    [InlineData("999999", "1 Мбит/с")]
    [InlineData("1234500", "1,23 Мбит/с")]
    [InlineData("1000000000", "1 Гбит/с")]
    [InlineData("1000000000000", "1 Тбит/с")]
    [InlineData("1000000000000000", "1 Пбит/с")]
    [InlineData("1000000000000000000", "1 Эбит/с")]
    [InlineData("-1", "—")]
    public void RatePromotesUnitsIncludingRoundedThresholds(string input, string expected) =>
        Assert.Equal(expected, DataRate.Format(decimal.Parse(input, CultureInfo.InvariantCulture), CultureInfo.GetCultureInfo("ru-RU")));

    [Fact]
    public void CountersUseMonotonicDurationAndSurviveChildRestartButResetOnNewConnection()
    {
        var t = new SessionTraffic(); t.Reset(100_000);
        Assert.True(t.Apply(new(1, 1000, 1000, 2000), 101_000));
        Assert.True(t.Apply(new(2, 3000, 9000, 4000), 103_000));
        var state = t.Snapshot(true, 103_000)!;
        Assert.Equal(9000, state.Downloaded); Assert.Equal(4000, state.Uploaded);
        Assert.Equal(32000m, state.DownloadBitsPerSecond); Assert.Equal(8000m, state.UploadBitsPerSecond);
        Assert.Null(t.Snapshot(true, 107_001)!.DownloadBitsPerSecond);
        Assert.Null(t.Snapshot(false, 103_000)!.DownloadBitsPerSecond);
        Assert.Equal(state.Downloaded, t.Snapshot(false, 103_000)!.Downloaded);
        t.EndProcess(); Assert.True(t.Apply(new(1, 1000, 3000, 1000), 110_000));
        Assert.Equal(12000, t.Snapshot(true, 110_000)!.Downloaded);
        Assert.Equal(state.SessionId, t.Snapshot(true, 110_000)!.SessionId);
        t.Reset(120_000);
        Assert.NotEqual(state.SessionId, t.Snapshot(false, 120_000)!.SessionId);
        Assert.Equal(0, t.Snapshot(false, 120_000)!.Downloaded);
    }

    [Fact]
    public void StaleReorderedResetAndOverflowSamplesCannotCreateSpikesOrEraseTotals()
    {
        var t = new SessionTraffic(); t.Reset(1000); t.Apply(new(2, 2000, 100, 100), 3000);
        foreach (var sample in new TrafficCounters[] { new(1, 3000, 200, 200), new(3, 2000, 200, 200), new(3, 3000, 90, 100), new(3, 3000, -1, 100) })
            Assert.False(t.Apply(sample, 4000));
        Assert.Equal(100, t.Snapshot(true, 4000)!.Downloaded);
        t.EndProcess(); Assert.False(t.Apply(new(1, 1000, long.MaxValue, 0), 5000));
        Assert.Equal(100, t.Snapshot(true, 5000)!.Downloaded);
    }

    [Theory]
    [InlineData("TRAFFIC_COUNTERS_V1|0|1000|0|0")]
    [InlineData("TRAFFIC_COUNTERS_V1|1|1000|01|0")]
    [InlineData("TRAFFIC_COUNTERS_V1|1|1000|-1|0")]
    [InlineData("TRAFFIC_COUNTERS_V1|1|1000|9223372036854775808|0")]
    [InlineData("TRAFFIC_COUNTERS_V1|1|1000|1|0|private-fixture")]
    [InlineData("TRAFFIC_COUNTERS_V1|1|1000|1|0\n")]
    public void NumericEventBoundaryRejectsInvalidCounters(string line) => Assert.Null(TrafficCounters.Parse(line));

    [Fact]
    public void CountsAreNotHashDiagnosticsAndLateRpcCannotRollBackNewerCounters()
    {
        string line = "TRAFFIC_COUNTERS_V1|1|1000|1024|512";
        Assert.Null(RuntimeEvents.Parse(line, new(), checking: true));
        Assert.NotNull(RuntimeEvents.Parse(line, new(), checking: false)!.Traffic);
        var t = new SessionTraffic(); t.Reset(1000); t.Apply(new(1, 1000, 1024, 512), 2000);
        var old = new ServiceSnapshot("vpn_ready", 0, 2, "vpn", "Ethernet", [], InstanceId: Guid.NewGuid(), Traffic: t.Snapshot(true, 2000));
        t.Apply(new(2, 2000, 2048, 1024), 3000);
        var current = old with { Traffic = t.Snapshot(true, 3000) };
        Assert.Equal(current.Traffic, SessionTraffic.PreserveLatest(current, old).Traffic);
        Assert.Equal(old.Traffic, SessionTraffic.PreserveLatest(current, old with { Generation = 3 }).Traffic);
    }
}

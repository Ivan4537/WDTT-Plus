using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RuntimePathTests
{
    private const long Now = 2_000_000_000;
    private static RuntimeEvent Sample(long sequence, string counts) => new("paths", "", Paths:
        RuntimePathSample.Parse($"RUNTIME_PATHS_V1|{sequence}|{Now}|{counts}", 36));

    [Fact]
    public void ReserveDiscoveryKeepsConfirmedConnectionAndDiagnosticResult()
    {
        var tracker = new RuntimePathTracker();
        Assert.False(tracker.Apply(Sample(1, "4|0|0|0|0|0|0"), Now));
        Assert.Equal("udp", tracker.Current);
        Assert.False(tracker.Apply(new("path_try", "", Value: "tcp"), Now));
        Assert.False(tracker.Apply(new("path_ready", "", Value: "tcp"), Now));
        Assert.Equal("udp", tracker.Current);
        Assert.False(tracker.Apply(Sample(2, "4|2|0|0|0|0|0"), Now));
        Assert.Equal("udp,tcp", tracker.Current);
        Assert.Contains("одновременно", RuntimePathSample.Describe(tracker.Current));
        var state = new ServiceSnapshot("vpn_ready", 0, 1, "vpn", "Ethernet", [], TransportPath: tracker.Current, TransportEpoch: 4);
        var probe = new ProxyCheck(1, Now, [new("vpn", "https_ok", 15, 204)], 4);
        Assert.True(ConnectionDiagnostics.IsCurrent(state, probe, Now));
    }

    [Fact]
    public void ActualLossInvalidatesOnceAndAWorkingReplacementRestoresThePath()
    {
        var tracker = new RuntimePathTracker();
        tracker.Apply(Sample(1, "4|0|0|0|0|0|0"), Now);
        Assert.True(tracker.Apply(Sample(2, "0|0|0|0|0|0|0"), Now));
        Assert.Empty(tracker.Current);
        Assert.False(tracker.Apply(new("path_try", "", Value: "tls"), Now));
        Assert.False(tracker.Apply(Sample(3, "0|0|0|0|0|0|0"), Now));
        Assert.False(tracker.Apply(Sample(4, "0|0|3|0|0|0|0"), Now));
        Assert.Equal("tls", tracker.Current);
        Assert.True(tracker.Apply(new("path_paused", ""), Now));
    }

    [Theory]
    [InlineData("RUNTIME_PATHS_V1|1|2000000000|37|0|0|0|0|0|0")]
    [InlineData("RUNTIME_PATHS_V1|1|2000000000|20|20|0|0|0|0|0")]
    [InlineData("RUNTIME_PATHS_V1|1|2000000000|01|0|0|0|0|0|0")]
    [InlineData("RUNTIME_PATHS_V1|1|2000000000|1|0|0|0|0|0|private")]
    [InlineData("RUNTIME_PATHS_V1|0|2000000000|1|0|0|0|0|0|0")]
    [InlineData("RUNTIME_PATHS_V1|1|0|1|0|0|0|0|0|0")]
    public void RejectsInvalidAndSecretBearingSamples(string line) => Assert.Null(RuntimePathSample.Parse(line, 36));

    [Fact]
    public void RejectsStaleOutOfOrderSamplesAndResetsForNewProcess()
    {
        var tracker = new RuntimePathTracker();
        tracker.Apply(Sample(4, "4|0|0|0|0|0|0"), Now);
        Assert.False(tracker.Apply(Sample(3, "0|0|0|0|0|0|0"), Now));
        Assert.False(tracker.Apply(Sample(5, "0|0|0|0|0|0|0"), Now + 10));
        Assert.Equal("udp", tracker.Current);
        tracker.Reset();
        tracker.Apply(Sample(1, "0|2|0|0|0|0|0"), Now);
        Assert.Equal("tcp", tracker.Current);
    }
}

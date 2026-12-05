using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RuntimeTelemetryTests
{
    private static readonly StartRequest Start = new() { Workers = 9 };
    private static WorkerTelemetry Sample(long sequence = 1, long sampledAt = 1000) => new(sequence, sampledAt, 9, 5, 3, 20, "reported");

    [Fact]
    public void DelayedRpcCannotOverwriteANewerSampleOrDropNewProbeMetadata()
    {
        var current = new ServiceSnapshot("vpn_ready", 0, 4, "vpn", "Ethernet", [], Workers: Sample(2));
        var incoming = current with { Workers = Sample(), Logs = [new(5, "info", "Проверка", 1)] };
        var selected = RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming, 1000);
        Assert.Equal(2, selected.Workers!.Sequence); Assert.Equal(incoming.Logs, selected.Logs);
        Assert.Equal(2, RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming with { Workers = null }, 1000).Workers!.Sequence);
        Assert.Null(RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming, 1006).Workers);
        Assert.Equal(incoming.Workers, RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming with { Generation = 5 }, 1000).Workers);
        Assert.Equal(incoming.Workers, RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming with { InstanceId = Guid.NewGuid() }, 1000).Workers);
        Assert.Equal(incoming.Workers, RuntimeTelemetryTracker.PreserveLatestSnapshot(current, incoming with { State = "waiting_network" }, 1000).Workers);
    }

    [Theory]
    [InlineData("20", "reported", 20)] [InlineData("19", "reported", 19)]
    [InlineData("unknown", "unknown", null)] [InlineData("conflict", "conflict", null)]
    public void FrameAcceptsOnlyCountsAndServerReportedEvidence(string server, string state, int? version)
    {
        var parsed = RuntimeEvents.Parse($"RUNTIME_STATUS_V1|1|1000|9|5|3|{server}", Start, false);
        Assert.Equal("telemetry", parsed?.Kind); Assert.Equal("", parsed?.Message);
        Assert.Equal(state, parsed!.Telemetry!.ServerVersionState);
        Assert.Equal(version, parsed.Telemetry.ServerVersion);
        Assert.Null(RuntimeEvents.Parse($"RUNTIME_STATUS_V1|1|1000|9|5|3|{server}", Start, true));
    }
    [Theory]
    [InlineData("RUNTIME_STATUS_V1|0|1000|9|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|0|9|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|18|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|10|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|5|6|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|05|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|5|3|020")]
    [InlineData("RUNTIME_STATUS_V1|9223372036854775808|1000|9|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|9223372036854775808|9|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|5|3|20|private-key")]
    [InlineData("prefix RUNTIME_STATUS_V1|1|1000|9|5|3|20")]
    [InlineData("RUNTIME_STATUS_V1|1|1000|9|5|3|20\nprivate-key")]
    public void MalformedMismatchedOrSecretBearingFramesAreRejected(string frame) => Assert.Null(RuntimeEvents.Parse(frame, Start, false));

    [Fact]
    public void ExpiredFutureAndReorderedSamplesCannotReviveOlderCounters()
    {
        var tracker = new RuntimeTelemetryTracker();
        Assert.True(tracker.Apply(Sample(), 1000));
        Assert.False(tracker.Apply(Sample(), 1000));
        Assert.False(tracker.Apply(Sample(2, 994), 1000));
        Assert.False(tracker.Apply(Sample(2, 1006), 1000));
        Assert.False(tracker.Apply(Sample(2, long.MaxValue), 1000));
        Assert.Equal(1, tracker.Snapshot("vpn_ready", 1005)!.Sequence);
        Assert.Null(tracker.Snapshot("vpn_ready", 1006));
        Assert.True(tracker.Apply(Sample(2, 1007), 1007));
        Assert.Equal(2, tracker.Snapshot("vpn_ready", 1007)!.Sequence);
        tracker.Reset(); Assert.Null(tracker.Snapshot("vpn_ready", 1007));
        Assert.True(tracker.Apply(Sample(1, 1007), 1007));
    }
    [Theory]
    [InlineData("proxy_ready", 3)] [InlineData("vpn_ready", 3)]
    [InlineData("connecting", 0)] [InlineData("waiting_network", 0)] [InlineData("suspended", 0)]
    public void WaitingAndSleepKeepRegisteredCountButCannotClaimEligibleTraffic(string state, int eligible)
    {
        var tracker = new RuntimeTelemetryTracker(); tracker.Apply(Sample(), 1000);
        var snapshot = tracker.Snapshot(state, 1000)!;
        Assert.Equal(5, snapshot.Registered); Assert.Equal(eligible, snapshot.Eligible);
        string report = DiagnosticReport.Build(new(state, 0, 1, "vpn", "Ethernet", [], Workers: Sample()), null, now: 1000);
        Assert.Contains($"допущено к передаче {eligible}", report);
    }
    [Theory]
    [InlineData("error")] [InlineData("disconnected")] [InlineData("checking_hashes")]
    [InlineData("trusted_network")] [InlineData("user_interaction_required")]
    public void FinishedOrUnrelatedOperationsDoNotExposeOldTelemetry(string state)
    {
        var tracker = new RuntimeTelemetryTracker(); tracker.Apply(Sample(), 1000);
        Assert.Null(tracker.Snapshot(state, 1000));
        string report = DiagnosticReport.Build(new(state, 0, 1, "vpn", "Ethernet", [], Workers: Sample()), null, now: 1000);
        Assert.DoesNotContain("сообщена сервером", report);
    }
    [Fact]
    public void ReportNeverSubstitutesLocalVersionAndDoesNotTreatCountsAsTrafficProof()
    {
        var state = new ServiceSnapshot("vpn_ready", 0, 1, "vpn", "Ethernet", [], Workers: Sample() with { ServerVersion = 19 });
        string report = DiagnosticReport.Build(state, null, now: 1000);
        Assert.Contains("v19, сообщена сервером", report);
        Assert.Contains("не отдельную проверку трафика каждого канала", report);
        Assert.DoesNotContain("HTTPS подтверждён", report);
        Assert.Contains("сервер не сообщил", DiagnosticReport.Build(state with { Workers = Sample() with { ServerVersion = null, ServerVersionState = "unknown" } }, null, now: 1000));
        Assert.Contains("разные версии", DiagnosticReport.Build(state with { Workers = Sample() with { ServerVersion = null, ServerVersionState = "conflict" } }, null, now: 1000));
        Assert.DoesNotContain("сообщена сервером", DiagnosticReport.Build(state, null, now: 1006));
        report = DiagnosticReport.Build(state with { Workers = Sample() with { ServerVersionState = "private-token" } }, null, now: 1000);
        Assert.DoesNotContain("private-token", report); Assert.DoesNotContain("сообщена сервером", report);
    }
}

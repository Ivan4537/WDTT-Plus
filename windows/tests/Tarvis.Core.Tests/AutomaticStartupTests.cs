using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class AutomaticStartupTests
{
    private static readonly Guid Instance = Guid.Parse("7059fbea-1b72-4e67-beb9-dc9d72fabda2");
    private static ServiceSnapshot Snapshot(string state = "disconnected", int? slot = null, long generation = 0, string mode = "auto")
        => new(state, slot, generation, mode, "Ethernet", [], InstanceId: Instance);
    private static RpcResponse Reply(ServiceSnapshot value, bool ok = true, string code = "ok") => new(PipeProtocol.Version, Guid.NewGuid(), ok, code, value);
    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }
    private sealed class Harness
    {
        public readonly Clock Clock = new();
        public readonly Queue<object> Reads = new();
        public ServiceSnapshot Last = Snapshot();
        public int Sends, Prepares, Polls;
        public bool Current = true;
        public Func<CancellationToken, Task<StartRequest>>? OnPrepare;
        public Func<StartRequest, RuntimeExpectation, CancellationToken, Task<RpcResponse>>? OnConnect;
        public AutomaticStartupConnection Runner() => new(Read, Prepare, Connect, () => Current, Clock,
            (duration, token) => { token.ThrowIfCancellationRequested(); Clock.Advance(duration); return Task.CompletedTask; });
        private Task<RpcResponse> Read(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Polls++;
            if (Reads.TryDequeue(out object? next))
            {
                if (next is Exception error) return Task.FromException<RpcResponse>(error);
                Last = (ServiceSnapshot)next;
            }
            return Task.FromResult(Reply(Last));
        }
        private Task<StartRequest> Prepare(CancellationToken token)
        { Prepares++; return OnPrepare?.Invoke(token) ?? Task.FromResult(new StartRequest { Slot = 0, Mode = "auto" }); }
        private Task<RpcResponse> Connect(StartRequest start, RuntimeExpectation expected, CancellationToken token)
        {
            Sends++; Assert.Equal(Instance, expected.InstanceId); Assert.Equal(0, expected.Generation);
            return OnConnect?.Invoke(start, expected, token) ?? Task.FromResult(Reply(Snapshot("connecting", 0, 2)));
        }
    }
    [Fact] public async Task StartsOnceAndWaitsForActualReadiness()
    {
        var h = new Harness(); h.Reads.Enqueue(Snapshot()); h.Reads.Enqueue(Snapshot("proxy_ready", 0, 2));
        var runner = h.Runner(); Assert.True((await runner.RunAsync(0, default)).Connected);
        Assert.Equal(1, h.Sends); Assert.Equal(1, h.Prepares);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(0, default)); Assert.Equal(1, h.Sends);
    }
    [Theory] [InlineData("io")] [InlineData("timeout")] [InlineData("cancelled_reply")]
    public async Task AReplyLostAfterDeliveryDoesNotRepeatTheCommand(string failure)
    {
        var h = new Harness(); h.Reads.Enqueue(Snapshot()); h.Reads.Enqueue(Snapshot("proxy_ready", 0, 2));
        h.OnConnect = (_, _, _) => Task.FromException<RpcResponse>(failure switch {
            "io" => new IOException(), "timeout" => new TimeoutException(), _ => new OperationCanceledException() });
        Assert.True((await h.Runner().RunAsync(0, new CancellationTokenSource().Token)).Connected); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task AnUnconfirmedSendIsNotRepeatedEvenAfterTimeout()
    {
        var h = new Harness { OnConnect = (_, _, _) => throw new IOException() };
        Assert.Equal("start_not_confirmed", (await h.Runner().RunAsync(0, default)).Code); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task WaitsForServiceInitializationBeforeSendingAnything()
    {
        var h = new Harness(); h.Reads.Enqueue(new IOException()); h.Reads.Enqueue(new OperationCanceledException());
        h.Reads.Enqueue(Snapshot()); h.Reads.Enqueue(Snapshot("proxy_ready", 0, 2));
        Assert.True((await h.Runner().RunAsync(0, new CancellationTokenSource().Token)).Connected); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task MissingServiceIsBoundedAndDoesNotPrepareCredentials()
    {
        var h = new Harness(); for (int i = 0; i < 35; i++) h.Reads.Enqueue(new IOException());
        Assert.Equal("service_unavailable", (await h.Runner().RunAsync(0, default)).Code);
        Assert.Equal(0, h.Sends); Assert.Equal(0, h.Prepares); Assert.InRange(h.Polls, 2, 31);
    }
    [Theory]
    [InlineData("service_other_user")]
    [InlineData("service_access_denied")]
    public async Task AccessFailureStopsStartupWithoutPreparingOrRetrying(string code)
    {
        var h = new Harness(); h.Reads.Enqueue(new LocalServiceAccessException(code));
        var result = await h.Runner().RunAsync(0, default);
        Assert.Equal(code, result.Code); Assert.Equal(LocalServiceAccess.Message(code), result.Message);
        Assert.Equal(0, h.Sends); Assert.Equal(0, h.Prepares); Assert.Equal(1, h.Polls);
    }
    [Fact] public async Task OtherWindowsAccountConnectionIsNotReplacedAtStartup()
    {
        var h = new Harness { Last = Snapshot("other_user_active") };
        Assert.Equal("other_windows_user", (await h.Runner().RunAsync(0, default)).Code);
        Assert.Equal(0, h.Sends); Assert.Equal(0, h.Prepares);
    }
    [Theory] [InlineData("proxy_ready", "auto")] [InlineData("vpn_ready", "vpn")]
    public async Task KeepsAnAlreadyReadySelectedConnection(string state, string mode)
    {
        var h = new Harness { Last = Snapshot(state, 0, 4, mode) };
        Assert.True((await h.Runner().RunAsync(0, default, mode)).Connected); Assert.Equal(0, h.Sends); Assert.Equal(0, h.Prepares);
    }
    [Theory] [InlineData("proxy_ready", 1, "auto")] [InlineData("checking_hashes", 0, "auto")] [InlineData("vpn_ready", 0, "vpn")]
    public async Task DoesNotReplaceAnotherOperationOrMode(string state, int slot, string mode)
    {
        var h = new Harness { Last = Snapshot(state, slot, 2, mode) };
        Assert.Equal("connection_active", (await h.Runner().RunAsync(0, default, "auto")).Code); Assert.Equal(0, h.Sends);
    }
    [Fact] public async Task ObservesAnExistingStartWithoutDuplicatingIt()
    {
        var h = new Harness(); h.Reads.Enqueue(Snapshot("connecting", 0, 2)); h.Reads.Enqueue(Snapshot("proxy_ready", 0, 2));
        Assert.True((await h.Runner().RunAsync(0, default)).Connected); Assert.Equal(0, h.Sends);
    }
    [Fact] public async Task AManualStopDuringPreparationInvalidatesTheConditionalStart()
    {
        int mutations = 0;
        var h = new Harness();
        h.OnConnect = (_, expected, _) => {
            var stopped = Snapshot(generation: 1);
            if (BackgroundStartGuard.CanStart(expected, stopped, false)) mutations++;
            return Task.FromResult(Reply(stopped, false, "runtime_changed"));
        };
        Assert.Equal("runtime_changed", (await h.Runner().RunAsync(0, default)).Code); Assert.Equal(0, mutations); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task ProfileSelectionChangedDuringPreparationPreventsSending()
    {
        var h = new Harness(); h.OnPrepare = _ => { h.Current = false; return Task.FromResult(new StartRequest()); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Runner().RunAsync(0, default)); Assert.Equal(0, h.Sends);
    }
    [Fact] public async Task ExplicitCancellationDuringPreparationPreventsSending()
    {
        using var cancel = new CancellationTokenSource(); var h = new Harness();
        h.OnPrepare = _ => { cancel.Cancel(); return Task.FromResult(new StartRequest()); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Runner().RunAsync(0, cancel.Token)); Assert.Equal(0, h.Sends);
    }
    [Fact] public async Task NeverConfirmsRemoteDesktopDisconnectInBackground()
    {
        var h = new Harness { OnPrepare = _ => Task.FromResult(new StartRequest { ConfirmRemoteDisconnect = true }) };
        Assert.Equal("profile_changed", (await h.Runner().RunAsync(0, default)).Code); Assert.Equal(0, h.Sends);
    }
    [Fact] public async Task ServiceRestartDoesNotCauseAnUnsolicitedSecondStart()
    {
        var h = new Harness(); h.Reads.Enqueue(Snapshot()); h.Reads.Enqueue(Snapshot() with { InstanceId = Guid.NewGuid() });
        Assert.Equal("service_restarted", (await h.Runner().RunAsync(0, default)).Code); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task WaitingForNetworkIsDeferredRatherThanReportedAsStopped()
    {
        var h = new Harness { OnConnect = (_, _, _) => Task.FromResult(Reply(Snapshot("waiting_network", 0, 1))) };
        h.Reads.Enqueue(Snapshot()); h.Reads.Enqueue(Snapshot("waiting_network", 0, 1));
        var result = await h.Runner().RunAsync(0, default);
        Assert.Equal("waiting_network", result.Code); Assert.True(result.Informational); Assert.Equal(1, h.Sends);
    }
    [Theory] [InlineData("user_interaction_required", "interaction_required")] [InlineData("trusted_network", "trusted_network")]
    [InlineData("error", "connection_failed")] [InlineData("disconnected", "runtime_changed")]
    public async Task PresentsTerminalOrDeferredStatesWithoutRetrying(string state, string code)
    {
        var h = new Harness { OnConnect = (_, _, _) => Task.FromResult(Reply(Snapshot(state, 0, 1))) };
        Assert.Equal(code, (await h.Runner().RunAsync(0, default)).Code); Assert.Equal(1, h.Sends);
    }
    [Fact] public async Task CaptchaAndBlockedTrafficAreNotSuccessfulAutoconnections()
    {
        var captcha = new Harness { Last = Snapshot("connecting", 0, 1) with { PendingCaptchas = 1 } };
        Assert.Equal("interaction_required", (await captcha.Runner().RunAsync(0, default)).Code);
        var quota = new Harness { Last = Snapshot("vpn_ready", 0, 1, "vpn") with { TrafficStatus = "quota_exhausted" } };
        Assert.Equal("traffic_blocked", (await quota.Runner().RunAsync(0, default)).Code);
    }
    [Theory] [InlineData("connecting")] [InlineData("vpn_ready")] [InlineData("proxy_ready")] [InlineData("waiting_network")]
    [InlineData("trusted_network")] [InlineData("checking_hashes")] [InlineData("user_interaction_required")]
    public void ConditionalGuardRejectsEveryActiveState(string state)
    { Assert.False(BackgroundStartGuard.CanStart(new(Instance, 2), Snapshot(state, 0, 2), false)); }
    [Fact] public void ConditionalGuardRejectsRestartStaleGenerationAndPendingDesiredConnection()
    {
        var current = Snapshot(); var expected = new RuntimeExpectation(Instance, 0);
        Assert.True(BackgroundStartGuard.CanStart(expected, current, false));
        Assert.False(BackgroundStartGuard.CanStart(expected, current, true));
        Assert.False(BackgroundStartGuard.CanStart(expected with { InstanceId = Guid.NewGuid() }, current, false));
        Assert.False(BackgroundStartGuard.CanStart(expected, current with { Generation = 1 }, false));
        Assert.False(BackgroundStartGuard.CanStart(expected with { InstanceId = Guid.Empty }, current, false));
        Assert.False(BackgroundStartGuard.CanStart(expected with { Generation = -1 }, current, false));
    }
    private static ProfileStore Store()
    {
        var s = new ProfileStore(); var p = s.Profiles[0]; p.Mode = "auto";
        p.Connection.Host = "vpn.example.org"; p.Connection.Password = "private-test-password"; p.Connection.Hashes = new string('a', 43);
        return s;
    }
    [Fact] public void ValidatesTheSavedProfileIncludingHashesForManagedProfiles()
    {
        var s = Store(); s.Profiles[0].VkTeams = false; Assert.Equal("", AutomaticStartupProfile.Problem(s));
        s.Profiles[0].Connection.Hashes = ""; Assert.NotEmpty(AutomaticStartupProfile.Problem(s));
        s.Profiles[0].Managed = true; Assert.NotEmpty(AutomaticStartupProfile.Problem(s));
        s.SelectedSlot = 2; Assert.NotEmpty(AutomaticStartupProfile.Problem(s));
    }
    [Fact] public void ConfigurationIdentityIgnoresPresentationButDetectsConnectionAndSelectionChanges()
    {
        var s = Store(); string first = AutomaticStartupProfile.Identity(s);
        s.Profiles[0].Name = "Renamed"; s.Profiles[0].AccessCheckedAt = 42; s.StorageRevision++;
        Assert.Equal(first, AutomaticStartupProfile.Identity(s));
        s.Profiles[0].Connection.Host = "changed.example.org"; Assert.NotEqual(first, AutomaticStartupProfile.Identity(s));
        s.SelectedSlot = 1; s.Profiles[1] = ProfileEdits.Clone(Store()).Profiles[0]; s.Profiles[1].Slot = 1;
        Assert.NotEqual(first, AutomaticStartupProfile.Identity(s)); Assert.DoesNotContain("private-test-password", first);
    }
}

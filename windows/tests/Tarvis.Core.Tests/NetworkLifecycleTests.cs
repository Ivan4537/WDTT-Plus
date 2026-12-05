using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

[Collection("Network lifecycle scheduling")]
public sealed class NetworkLifecycleTests
{
    [Fact]
    public void SuspendAndDuplicateResumeRetainOneRuntimeAndDoNotRepeatDiscovery()
    {
        var lifecycle = new NetworkLifecycle();
        Assert.Equal(["DEVICE_SLEEP", "PAUSE"], lifecycle.Update(true, true));
        Assert.False(lifecycle.Available);
        Assert.Empty(lifecycle.Update(true, true));
        Assert.Equal(["DEVICE_WAKE", "RESUME"], lifecycle.Update(false, true));
        Assert.True(lifecycle.Available);
        Assert.Empty(lifecycle.Update(false, true));
    }
    [Fact]
    public void OfflineWakeDoesNotResumeUserTrafficUntilTheNetworkReturns()
    {
        var lifecycle = new NetworkLifecycle();
        lifecycle.Update(true, true);
        Assert.Equal(["CONNECTION_OFFLINE", "DEVICE_WAKE"], lifecycle.Update(false, false));
        Assert.False(lifecycle.Available);
        Assert.Empty(lifecycle.Update(false, false));
        Assert.Equal(["CONNECTION_ONLINE", "RESUME"], lifecycle.Update(false, true));
        Assert.True(lifecycle.Available);
    }
    [Fact]
    public void NetworkRecoveryDuringSleepDoesNotResumeUntilWake()
    {
        var lifecycle = new NetworkLifecycle();
        Assert.Equal(["CONNECTION_OFFLINE", "PAUSE"], lifecycle.Update(false, false));
        Assert.Equal(["DEVICE_SLEEP"], lifecycle.Update(true, false));
        Assert.Equal(["CONNECTION_NETWORK", "CONNECTION_ONLINE"], lifecycle.Update(true, true, true));
        Assert.False(lifecycle.Available);
        Assert.Equal(["DEVICE_WAKE", "RESUME"], lifecycle.Update(false, true));
    }
    [Fact]
    public void AddressChangeResetsDiscoveryOnceEvenWhenStillOnline()
    {
        var lifecycle = new NetworkLifecycle();
        Assert.Equal(["CONNECTION_NETWORK", "CONNECTION_ONLINE"], lifecycle.Update(false, true, true));
        Assert.Empty(lifecycle.Update(false, true));
    }
    [Theory]
    [InlineData("suspended")]
    [InlineData("waiting_network")]
    public void PausedVpnReportPreservesFirewallAndInvalidatesOldHttps(string state)
    {
        var snapshot = new ServiceSnapshot(state, 0, 4, "vpn", "Ethernet", [], TransportEpoch: 3, VpnInterfaceIndex: 9);
        var probe = new ProxyCheck(4, 100, [new("vpn", "https_ok", 1)], 2);
        string report = DiagnosticReport.Build(snapshot, probe);
        Assert.Contains("защита от обхода сохранены", report);
        Assert.DoesNotContain("HTTPS подтверждён", report);
        Assert.DoesNotContain("Системный VPN не активен", report);
        Assert.DoesNotContain("Сервис недоступен", report);
    }
    [Fact]
    public async Task NotificationStormIsBoundedAndKeepsTheLatestPowerState()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0, concurrent = 0;
        await using var pump = new NetworkNotificationPump(async (sleeping, token) =>
        {
            Assert.Equal(1, Interlocked.Increment(ref concurrent));
            if (Interlocked.Increment(ref count) == 1)
            { Assert.True(sleeping); entered.SetResult(); await release.Task.WaitAsync(token); }
            else { Assert.False(sleeping); resumed.TrySetResult(); }
            Interlocked.Decrement(ref concurrent);
        }, TimeSpan.FromHours(1));
        pump.Notify(true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 10000; i++) pump.Notify(i % 2 == 0);
        release.SetResult();
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pump.DisposeAsync();
        Assert.Equal(2, count);
        pump.Notify(true);
        Assert.Equal(2, count);
    }
    [Fact]
    public async Task DisposalCancelsAnInFlightObservationAndStopsPolling()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        var pump = new NetworkNotificationPump(async (_, token) =>
        { Interlocked.Increment(ref count); entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); }, TimeSpan.FromMilliseconds(10));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pump.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, count);
        pump.Notify();
        await pump.DisposeAsync();
    }
}

// These tests gate continuations to verify coalescing. Crypto/IO stress tests
// running concurrently can starve their five-second scheduling watchdog on a
// single-core Windows VM; isolate the scheduler, keeping the bound unchanged.
[CollectionDefinition("Network lifecycle scheduling", DisableParallelization = true)]
public sealed class NetworkLifecycleSchedulingCollection { }

using Tarvis.Protocol;
using Tarvis.Service;

namespace Tarvis.Core.Tests
{
    public sealed class TransportRuntimeStartTests
    {
        [Fact] public async Task ManualGuiConnectAcknowledgesTeamsRetryAndKeepsTheGenerationGuard()
        {
            var runtime = new TransportRuntime();
            var start = new StartRequest { VkTeams = true };
            var expected = new RuntimeExpectation(Guid.NewGuid(), 40);
            using var cancellation = new CancellationTokenSource();
            await runtime.ConnectIfCurrentAsync(start, expected, cancellation.Token);
            var call = Assert.IsType<TransportRuntime.StartCall>(runtime.LastStart);
            Assert.Same(start, call.Start); Assert.Same(expected, call.Expected);
            Assert.True(call.ReplaceCurrent); Assert.True(call.RetryPending);
            Assert.False(call.CheckHashes); Assert.Equal(cancellation.Token, call.Token);
        }

        [Fact] public async Task DirectManualConnectAlsoAcknowledgesTeamsRetry()
        {
            var runtime = new TransportRuntime();
            await runtime.ConnectAsync(new() { VkTeams = true }, default);
            Assert.True(runtime.LastStart!.RetryPending);
            Assert.Null(runtime.LastStart.Expected);
        }

        [Fact] public async Task BackgroundStartupNeverAcknowledgesAnUncertainTeamsAttempt()
        {
            var runtime = new TransportRuntime();
            var expected = new RuntimeExpectation(Guid.NewGuid(), 40);
            await runtime.ConnectIfIdleAsync(new() { VkTeams = true }, expected, default);
            Assert.False(runtime.LastStart!.RetryPending);
            Assert.False(runtime.LastStart.ReplaceCurrent);
            Assert.Same(expected, runtime.LastStart.Expected);
        }

        [Fact] public async Task BackgroundStartupCannotConfirmRemoteDisconnection()
        {
            var runtime = new TransportRuntime();
            await Assert.ThrowsAsync<ArgumentException>(() => runtime.ConnectIfIdleAsync(
                new() { ConfirmRemoteDisconnect = true }, new(Guid.NewGuid(), 40), default));
            Assert.Null(runtime.LastStart);
        }

        [Fact] public async Task HashChecksNeverAcknowledgeTeamsRetry()
        {
            var runtime = new TransportRuntime();
            await runtime.CheckHashesAsync(new(), default);
            Assert.True(runtime.LastStart!.CheckHashes);
            Assert.False(runtime.LastStart.RetryPending);
        }
    }
}

namespace Tarvis.Service
{
    // Execute the production command entry points without a Windows service,
    // a child process, provider requests or any host networking changes.
    internal sealed partial class TransportRuntime
    {
        internal sealed record StartCall(StartRequest Start, bool CheckHashes, CancellationToken Token,
            RuntimeExpectation? Expected, bool ReplaceCurrent, bool RetryPending);
        internal StartCall? LastStart { get; private set; }
        private Task StartAsync(StartRequest start, bool checkHashes, CancellationToken token,
            RuntimeExpectation? expected = null, bool replaceCurrent = false, bool retryPending = false)
        {
            LastStart = new(start, checkHashes, token, expected, replaceCurrent, retryPending);
            return Task.CompletedTask;
        }
    }
}

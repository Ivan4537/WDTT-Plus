using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ServerMutationGateTests
{
    [Theory][InlineData(false)][InlineData(true)]
    public async Task DisconnectWaitsForMutationAndRecoveryEvenWhenTheResultFails(bool failure)
    {
        var gate = new ServerMutationGate();
        var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool finished = false;
        var operation = gate.RunAsync(async () =>
        {
            await response.Task;
            finished = true;
            if (failure) throw new IOException();
            return 42;
        });
        var pending = gate.Completion!;
        Assert.NotNull(pending); Assert.False(pending.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync(() => Task.FromResult(0)));
        response.SetResult();
        await pending;
        Assert.True(finished); Assert.Null(gate.Completion);
        if (failure) await Assert.ThrowsAsync<IOException>(() => operation);
        else Assert.Equal(42, await operation);
        Assert.Equal(7, await gate.RunAsync(() => Task.FromResult(7)));
    }
}

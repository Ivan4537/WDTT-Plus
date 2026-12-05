using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionCommandsTests
{
    private static RpcResponse Reply(string state = "disconnected", bool ok = true) => new(PipeProtocol.Version, Guid.NewGuid(), ok,
        ok ? "ok" : "failed", new(state, 1, 2, "vpn", "Ethernet", []));
    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData("connect")]
    [InlineData("connect_if_idle")]
    [InlineData("connect_if_current")]
    [InlineData("resume_trusted")]
    [InlineData("check_hashes")]
    public async Task ExitDrainsAnAlreadySentStartBeforeStopping(string operation)
    {
        var delivered = Pending<bool>(); var answer = Pending<RpcResponse>(); var calls = new List<string>();
        var commands = new ConnectionCommands(async (request, token) =>
        {
            calls.Add(request.Operation);
            if (request.Operation == "disconnect") return Reply();
            Assert.False(token.CanBeCanceled); delivered.SetResult(true);
            return await answer.Task;
        });
        using var cancel = new CancellationTokenSource();
        var start = commands.SendAsync(new() { Operation = operation }, cancel.Token);
        await delivered.Task;
        cancel.Cancel();
        var exit = commands.StopForExitAsync(() => false);
        Assert.False(exit.IsCompleted); Assert.Equal(new[] { operation }, calls);
        answer.SetResult(Reply("vpn_ready"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        await exit;
        Assert.Equal(new[] { operation, "disconnect" }, calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commands.SendAsync(new() { Operation = operation }));
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task AQueuedSecondStartCannotRunAfterExit()
    {
        var answer = Pending<RpcResponse>(); var calls = new List<string>();
        var commands = new ConnectionCommands((request, _) =>
        {
            calls.Add(request.Operation);
            return request.Operation == "disconnect" ? Task.FromResult(Reply()) : answer.Task;
        });
        var first = commands.SendAsync(new() { Operation = "connect" });
        var second = commands.SendAsync(new() { Operation = "connect_if_idle" });
        var exit = commands.StopForExitAsync(() => false);
        answer.SetResult(Reply("connecting")); await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second); await exit;
        Assert.Equal(new[] { "connect", "disconnect" }, calls);
    }

    [Theory]
    [InlineData("vpn_ready", true)]
    [InlineData("connecting", true)]
    [InlineData("waiting_network", true)]
    [InlineData("trusted_resume_required", true)]
    [InlineData("disconnected", false)]
    public async Task ExitNeedsAnExplicitSuccessfulStop(string state, bool ok)
    {
        var commands = new ConnectionCommands((_, _) => Task.FromResult(Reply(state, ok)));
        await Assert.ThrowsAsync<IOException>(() => commands.StopForExitAsync(() => false));
    }

    [Fact]
    public async Task ADeadServiceNeedsNoPipeButStillBlocksNewStarts()
    {
        int sends = 0;
        var commands = new ConnectionCommands((_, _) => { sends++; throw new IOException(); });
        await commands.StopForExitAsync(() => true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commands.SendAsync(new() { Operation = "connect" }));
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task CannotCloseWhenServiceStateIsUnknownAndPipeFailed()
    {
        var commands = new ConnectionCommands((_, _) => throw new IOException());
        await Assert.ThrowsAsync<IOException>(() => commands.StopForExitAsync(() => false));
    }

    [Fact]
    public async Task OtherWindowsAccountCanExitWithoutStoppingTheOwnersConnection()
    {
        int sends = 0;
        var commands = new ConnectionCommands((_, _) => { sends++; throw new IOException(); });
        await commands.StopForExitAsync(() => false, () => true);
        Assert.Equal(0, sends);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commands.SendAsync(new() { Operation = "connect" }));
    }
    [Fact] public async Task ServiceCanConfirmThatOnlyAnotherUsersConnectionRemains()
    {
        var commands = new ConnectionCommands((_, _) => Task.FromResult(Reply("other_user_active")));
        await commands.StopForExitAsync(() => false);
    }

    [Fact]
    public async Task AccessDenialAloneCannotAbandonTheOwnersConnection()
    {
        var commands = new ConnectionCommands((_, _) => throw new LocalServiceAccessException("service_access_denied"));
        await Assert.ThrowsAsync<LocalServiceAccessException>(() => commands.StopForExitAsync(() => false, () => false));
    }

    [Fact]
    public async Task AnotherAccountPolicyStillWaitsForAnInFlightCommand()
    {
        var answer = Pending<RpcResponse>();
        var commands = new ConnectionCommands((_, _) => answer.Task);
        var start = commands.SendAsync(new() { Operation = "connect" });
        var exit = commands.StopForExitAsync(() => false, () => true);
        Assert.False(exit.IsCompleted);
        answer.SetResult(Reply()); await start; await exit;
    }

    [Fact]
    public async Task CanCloseWhenServiceStoppedDuringTheRequest()
    {
        bool stopped = false;
        var commands = new ConnectionCommands((_, _) => { stopped = true; throw new IOException(); });
        await commands.StopForExitAsync(() => stopped);
    }

    [Fact]
    public async Task FailedExitCanBeRetriedAndDoesNotResendAStart()
    {
        int sends = 0;
        var commands = new ConnectionCommands((request, _) =>
        {
            sends++; Assert.Equal("disconnect", request.Operation);
            return sends == 1 ? Task.FromException<RpcResponse>(new IOException()) : Task.FromResult(Reply());
        });
        await Assert.ThrowsAsync<IOException>(() => commands.StopForExitAsync(() => false));
        commands.CancelExit();
        await commands.StopForExitAsync(() => false);
        Assert.Equal(2, sends);
    }

    [Fact]
    public async Task CancelBeforeDeliveryDoesNotSendCredentials()
    {
        int sends = 0;
        var commands = new ConnectionCommands((_, _) => { sends++; return Task.FromResult(Reply()); });
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commands.SendAsync(new() { Operation = "connect" }, cancel.Token));
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task AFailedStartStillAllowsTheFinalStop()
    {
        var calls = new List<string>();
        var commands = new ConnectionCommands((request, _) =>
        {
            calls.Add(request.Operation);
            return request.Operation == "disconnect" ? Task.FromResult(Reply()) : Task.FromException<RpcResponse>(new IOException());
        });
        await Assert.ThrowsAsync<IOException>(() => commands.SendAsync(new() { Operation = "connect" }));
        await commands.StopForExitAsync(() => false);
        Assert.Equal(new[] { "connect", "disconnect" }, calls);
    }
}

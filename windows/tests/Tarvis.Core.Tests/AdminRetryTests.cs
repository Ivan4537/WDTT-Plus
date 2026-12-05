using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class AdminRetryTests
{
    private sealed class Transport(Func<int, byte[]> result) : IAdminTransport
    {
        public int Calls;
        public readonly List<ServerAccess> Targets = [];
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Targets.Add(access);
            return Task.FromResult(result(++Calls));
        }
    }

    [Theory]
    [InlineData("timeout")][InlineData("dns")][InlineData("connection_refused")]
    [InlineData("network_unreachable")][InlineData("connection_closed")]
    [InlineData("authentication_timeout")][InlineData("command_timeout")][InlineData("command_connection")]
    public async Task TemporaryReadFailureRetriesOnceWithTheSamePinnedTarget(string code)
    {
        var access = AdminTests.Access();
        var transport = new Transport(n =>
        {
            if (n == 1) { access.Host = "changed.example"; access.HostKey = "SHA256:" + new string('B', 43); throw new AdminException(code); }
            return AdminTests.Response();
        });
        await new AdminClient(transport).RunAsync(access, AdminOperation.List());
        Assert.Equal(2, transport.Calls);
        Assert.All(transport.Targets, target => { Assert.Equal("127.0.0.1", target.Host); Assert.Equal(AdminTests.Access().HostKey, target.HostKey); });
    }
    [Fact]
    public async Task PersistentReadFailureStopsAfterTwoAttempts()
    {
        var transport = new Transport(_ => throw new AdminException("timeout"));
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), AdminOperation.List()));
        Assert.Equal("timeout", error.Code); Assert.Equal(2, transport.Calls);
    }
    [Theory]
    [InlineData("host_key")][InlineData("authentication")][InlineData("main_password")]
    [InlineData("private_key")][InlineData("network_denied")][InlineData("sudo")]
    [InlineData("rejected")][InlineData("uncertain")][InlineData("invalid_response")]
    public async Task NonTransientReadFailuresNeverRetry(string code)
    {
        var transport = new Transport(_ => throw new AdminException(code));
        await Assert.ThrowsAsync<AdminException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), AdminOperation.List()));
        Assert.Equal(1, transport.Calls);
    }
    public static IEnumerable<object[]> Mutations()
    {
        yield return [AdminOperation.Create("Client", 30)];
        foreach (string action in new[] { "delete", "unbind", "activate", "deactivate" })
            yield return [AdminOperation.Client(action, AdminTests.ClientPassword)];
        foreach (string action in new[] { "restart", "reset-traffic", "cleanup-expired", "cleanup-orphans", "refresh-public-ip" })
            yield return [AdminOperation.Maintenance(action)];
        yield return [AdminOperation.StoredBackup("backup-delete", AdminMaintenanceTests.Id)];
        yield return [AdminOperation.CreateBackup()];
        yield return [AdminOperation.ConfigureBackups(true, 24, 14)];
        yield return [AdminOperation.Settings("1.1.1.1", 50, "56000,56001,9000", "auto")];
    }
    [Theory][MemberData(nameof(Mutations))]
    public async Task MutationsAreNeverRetriedEvenForAnApparentlyTransientError(AdminOperation operation)
    {
        var transport = new Transport(_ => throw new AdminException("connection_closed"));
        await Assert.ThrowsAsync<AdminException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), operation));
        Assert.Equal(1, transport.Calls);
    }
    [Fact]
    public async Task CancellingDuringTheRetryDelayNeverOpensAnotherConnection()
    {
        using var cancel = new CancellationTokenSource();
        var transport = new Transport(_ => { cancel.CancelAfter(50); throw new AdminException("timeout"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), AdminOperation.List(), cancel.Token));
        Assert.Equal(1, transport.Calls);
    }
    [Fact]
    public async Task MalformedSuccessfulResponseIsNotRetried()
    {
        var transport = new Transport(_ => "invalid"u8.ToArray());
        var error = await Assert.ThrowsAsync<AdminException>(() => new AdminClient(transport).RunAsync(AdminTests.Access(), AdminOperation.List()));
        Assert.Equal("invalid_response", error.Code); Assert.Equal(1, transport.Calls);
    }
}

using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class ServerDiagnosticsTests
{
    private sealed class Host(string output = "FORMAT=1\nEND=1\n") : IDeployTransport, IDeploySession
    {
        public int Calls;
        public bool Fail;
        public string FailureCode = "timeout";
        public bool Elevated;
        public bool Mutating;
        public string Script = "";
        public Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token)
        { Calls++; Elevated = access.Sudo; if (Fail) throw new AdminException(FailureCode); return Task.FromResult<IDeploySession>(this); }
        public Task<string> RunAsync(string script, bool mutating, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Script = script; Mutating = mutating; return Task.FromResult(output); }
        public Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token) => throw new InvalidOperationException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Admin : IAdminTransport
    {
        public List<AdminOperation> Calls = [];
        public Task<byte[]> ExecuteAsync(ServerAccess access, AdminOperation operation, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Calls.Add(operation); return Task.FromResult(AdminTests.Response(AdminTests.Client("private-client"))); }
    }
    [Fact]
    public async Task DiagnosticsOnlyReadsAndNeverExportsCredentialsOrClientNames()
    {
        var host = new Host(); var admin = new Admin(); var access = AdminTests.Access(); access.Sudo = true;
        var report = await new ServerDiagnostics(host, new AdminClient(admin)).CollectAsync(access, 56000, 56001);
        Assert.False(host.Elevated); Assert.False(host.Mutating); Assert.True(access.Sudo);
        Assert.All(admin.Calls, operation => Assert.False(operation.Mutating));
        Assert.Equal(new[] { "list", "backup-status" }, admin.Calls.Select(x => x.Name));
        Assert.DoesNotContain(access.Password, host.Script); Assert.DoesNotContain(access.MainPassword, host.Script);
        string text = report.Text(0);
        foreach (string secret in new[] { access.Password, access.MainPassword, "private-client", "203.0.113.17", AdminTests.ClientPassword }) Assert.DoesNotContain(secret, text);
    }
    [Fact]
    public async Task SystemFailureDoesNotBecomeSuccessfulSshOrDiscardIndependentAdminResult()
    {
        var report = await new ServerDiagnostics(new Host { Fail = true }, new AdminClient(new Admin())).CollectAsync(AdminTests.Access(), 56000, 56001);
        Assert.Contains(report.Items, x => x.Title == "SSH и проверка системы" && x.Warning);
        Assert.DoesNotContain(report.Items, x => x.Title == "SSH и ключ сервера");
        Assert.Contains(report.Items, x => x.Title == "Управление TARVIS" && x.Status == "Доступно");
    }
    [Theory]
    [InlineData("host_key")]
    [InlineData("authentication")]
    [InlineData("private_key")]
    public async Task DefinitiveSshRejectionDoesNotRepeatCredentials(string code)
    {
        var host = new Host { Fail = true, FailureCode = code }; var admin = new Admin();
        var report = await new ServerDiagnostics(host, new AdminClient(admin)).CollectAsync(AdminTests.Access(), 56000, 56001);
        Assert.Equal(1, host.Calls); Assert.Empty(admin.Calls);
        Assert.Contains(report.Items, x => x.Title == "Управление TARVIS" && x.Status == "Не проверено");
    }
    [Fact]
    public void MissingDuplicatedAndUnrecognizedFactsAreNotReportedAsHealthy()
    {
        string output = "FORMAT=1\nSERVICE=active\nSERVICE=failed\nOS=private-host\nCPU=secret\nDTLS_LISTEN=yes\nDTLS_LISTEN=no\nPASSWORD=secret\n";
        var items = ServerDiagnostics.Parse(output, 100, 110);
        Assert.Contains(items, x => x.Title == "Служба TARVIS" && x.Warning);
        Assert.Contains(items, x => x.Title == "UDP-порт DTLS" && x.Warning);
        Assert.Contains(items, x => x.Title == "Полнота отчёта" && x.Warning);
        string text = new ServerDiagnosticReport(DateTimeOffset.UtcNow, items).Text(0);
        Assert.DoesNotContain("private-host", text); Assert.DoesNotContain("secret", text);
    }
    [Fact]
    public async Task CancelledOrInvalidRequestDoesNotStartRemoteCommands()
    {
        var host = new Host(); var collect = new ServerDiagnostics(host, new AdminClient(new Admin()));
        await Assert.ThrowsAsync<ArgumentException>(() => collect.CollectAsync(AdminTests.Access(), 0, 56001));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collect.CollectAsync(AdminTests.Access(), 56000, 56001, cancellation.Token));
        Assert.Empty(host.Script);
    }
}

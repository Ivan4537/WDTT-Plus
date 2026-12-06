namespace Tarvis.Core.Tests;

public sealed class TeamsServiceDiagnosticsTests
{
    [Fact] public async Task ReachabilityUsesOnlyTwoPublicHostsAndDoesNotConfirmGuestAccess()
    {
        var seen = new List<string>();
        var values = await TeamsServiceDiagnostics.CollectAsync((host, _) => { lock (seen) seen.Add(host); return Task.FromResult(host.StartsWith("u.") ? 200 : 404); });
        Assert.Equal(new[] { "calls.okcdn.ru", "u.myteam.vmailru.net" }, seen.Order().ToArray());
        Assert.All(values, value => Assert.Equal("http_response", value.State));
        Assert.Contains("404", TeamsServiceDiagnostics.Describe(values.Single(x => x.HttpStatus == 404)));
    }
    [Theory]
    [InlineData("NETWORK_CHANGED", "network_changed")]
    [InlineData("NETWORK_BLOCKED", "network_blocked")]
    [InlineData("NETWORK_REQUIRED", "network_unavailable")]
    [InlineData("TLS", "tls")]
    [InlineData("TIMEOUT", "timeout")]
    [InlineData("private-provider-response", "network")]
    public async Task NetworkFailuresStayBoundedAndDoNotPreventReportCollection(string code, string state)
    {
        var values = await TeamsServiceDiagnostics.CollectAsync((_, _) => throw new VkAccountException(code));
        Assert.Equal(2, values.Count); Assert.All(values, value => Assert.Equal(state, value.State));
        Assert.DoesNotContain("private-provider-response", string.Join(';', values.Select(TeamsServiceDiagnostics.Describe)));
    }
    [Fact] public async Task CancellationIsNotReportedAsAServiceRefusal()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TeamsServiceDiagnostics.CollectAsync((_, token) => Task.FromCanceled<int>(token), cancel.Token));
    }
}

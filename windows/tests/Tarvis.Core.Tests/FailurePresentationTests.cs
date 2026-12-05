using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class FailurePresentationTests
{
    [Theory]
    [InlineData(SocketError.HostNotFound, "dns_failed")]
    [InlineData(SocketError.ConnectionRefused, "connection_refused")]
    [InlineData(SocketError.NetworkUnreachable, "network_unreachable")]
    [InlineData(SocketError.ConnectionReset, "connection_closed")]
    [InlineData(SocketError.AccessDenied, "network_access_denied")]
    [InlineData(SocketError.TimedOut, "timeout")]
    public void WrappedSocketEvidenceSurvivesWithoutRawText(SocketError socket, string code)
    {
        var error = new HttpRequestException("secret-url", new IOException("private-file", new SocketException((int)socket)));
        Assert.Equal(code, NetworkFailure.Code(error));
        Assert.NotNull(NetworkFailure.Detail(code));
        Assert.DoesNotContain("secret", StatusText.Probe(code));
        Assert.DoesNotContain("не подтверждено", StatusText.Probe(code));
    }

    [Fact]
    public void TlsDoesNotClaimCertificateOrOtherVpnWithoutEvidence()
    {
        var error = new HttpRequestException(HttpRequestError.SecureConnectionError, "secret", new AuthenticationException());
        Assert.Equal("tls_failed", NetworkFailure.Code(error));
        string text = NetworkFailure.Detail(NetworkFailure.Code(error))!;
        Assert.DoesNotContain("сертификат", text); Assert.DoesNotContain("VPN", text);
    }

    [Fact]
    public void UnknownErrorTextCannotSelectAReasonOrLeakSecrets()
    {
        var error = new IOException("DNS certificate timeout password=secret");
        Assert.Equal("connection_failed", NetworkFailure.Code(error));
        Assert.Null(NetworkFailure.Detail("future_code"));
        Assert.DoesNotContain("secret", LocalOperationFailure.Message(error));
        Assert.DoesNotContain("DNS", NetworkFailure.RemoteMessage(false, null, null, NetworkFailure.Code(error)));
        Assert.Contains("журнал", LocalOperationFailure.Message(new COMException("secret", unchecked((int)0x80070070))));
        Assert.Contains("места", LocalOperationFailure.Message(new IOException("secret", unchecked((int)0x80070070))));
    }

    private sealed class Handler(Exception? failure = null, int status = 200) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++; token.ThrowIfCancellationRequested();
            if (failure != null) throw failure;
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("secret-response") };
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(61));
            return Task.FromResult(response);
        }
    }
    private static Profile Profile() => new() { CapabilityKey = new string('k', 32), CapabilityUrl = "https://wdttplus.ru/opaque/access" };

    [Theory]
    [InlineData(429, "2 мин.", true)] [InlineData(503, "Сервис вернул ошибку", true)]
    [InlineData(504, "вовремя", true)] [InlineData(302, "перенаправление", false)]
    [InlineData(418, "Не удалось выполнить запрос", false)] [InlineData(403, "отклонил", false)]
    public async Task HttpReasonPreservesAccessPolicyAndDoesNotRetry(int status, string fragment, bool temporary)
    {
        var handler = new Handler(status: status); using var gateway = new RemoteGateway(handler);
        var error = await Assert.ThrowsAsync<RemoteRequestException>(() => gateway.StatusAsync(Profile(), Guid.NewGuid(), default));
        Assert.Contains(fragment, error.Message); Assert.Equal(temporary, error.TemporarilyUnavailable);
        Assert.Equal(status == 403, error.Authoritative); Assert.DoesNotContain("secret", error.Message); Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task InvalidServiceDocumentIsNotBlamedOnUserInputAndDoesNotGrantOfflineAccess()
    {
        var handler = new Handler(); using var gateway = new RemoteGateway(handler);
        var error = await Assert.ThrowsAsync<RemoteRequestException>(() => gateway.StatusAsync(Profile(), Guid.NewGuid(), default));
        Assert.Contains("Ответ сервиса", error.Message); Assert.False(error.TemporarilyUnavailable);
        Assert.False(error.Authoritative); Assert.Equal(1, handler.Count); Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public async Task DnsFailureRetainsOfflinePolicyAndCallerCancellationIsNotTimeout()
    {
        var handler = new Handler(new HttpRequestException(HttpRequestError.NameResolutionError, "secret"));
        using var gateway = new RemoteGateway(handler);
        var error = await Assert.ThrowsAsync<RemoteRequestException>(() => gateway.StatusAsync(Profile(), Guid.NewGuid(), default));
        Assert.Contains("DNS", error.Message); Assert.True(error.TemporarilyUnavailable); Assert.False(error.Authoritative);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.StatusAsync(Profile(), Guid.NewGuid(), cancellation.Token));
    }
}

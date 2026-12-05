using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProxyDiagnosticsTests
{
    [Theory]
    [InlineData("socks5", false)] [InlineData("socks5", true)]
    [InlineData("http", false)] [InlineData("http", true)]
    public async Task RealTcpProxyAndTlsProveForwardingAndAuthentication(string protocol, bool auth)
    {
        await using var server = new ProxyServer(protocol, auth);
        var request = Request(server.Port, auth);
        using var handler = ProxyDiagnostics.CreateHandler(request, protocol);
        handler.SslOptions.CertificateChainPolicy = FixtureTrust(server.Certificate);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == server.Certificate.Thumbprint;
        var result = await ProxyDiagnostics.SendAsync(handler, protocol, new Uri("https://fixture.invalid/check"), TimeSpan.FromSeconds(5), default);
        Assert.Equal("https_ok", result.Code); Assert.Equal(204, result.HttpStatus);
        Assert.Equal("fixture.invalid:443", server.Target);
        Assert.Equal(auth ? "test-user:test-password" : "", server.Authentication);
        Assert.Contains("GET /check HTTP/1.1", server.Request);
        Assert.DoesNotContain("test-password", result.ToString());
    }
    [Fact]
    public async Task UntrustedTlsCertificateIsNotAccepted()
    {
        await using var server = new ProxyServer("http", false);
        using var handler = ProxyDiagnostics.CreateHandler(Request(server.Port, false), "http");
        // Keep the server untrusted without Windows fetching system root lists.
        // Preserve the handler's validation callback so an accept-all regression
        // still forwards the request and fails this real TCP/TLS test.
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=unrelated-test-root", rootKey, HashAlgorithmName.SHA256);
        using var unrelatedRoot = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        handler.SslOptions.CertificateChainPolicy = FixtureTrust(unrelatedRoot);
        handler.ConnectTimeout = TimeSpan.FromSeconds(30);
        var result = await ProxyDiagnostics.SendAsync(handler, "http", new Uri("https://fixture.invalid/check"), TimeSpan.FromSeconds(30), default);
        Assert.Equal("tls_failed", result.Code); Assert.Null(result.HttpStatus);
        Assert.Empty(server.Request);
    }
    [Theory]
    [InlineData("http")] [InlineData("socks5")]
    public async Task UnicodeProxyCredentialsKeepTheirUtf8Value(string protocol)
    {
        await using var server = new ProxyServer(protocol, true, acceptedCredentials: "пользователь:пароль🔐");
        var request = Request(server.Port, true); request.Options.ProxyUsername = "пользователь"; request.Options.ProxyPassword = "пароль🔐";
        using var handler = ProxyDiagnostics.CreateHandler(request, protocol);
        handler.SslOptions.CertificateChainPolicy = FixtureTrust(server.Certificate);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == server.Certificate.Thumbprint;
        var result = await ProxyDiagnostics.SendAsync(handler, protocol, new Uri("https://fixture.invalid/"), TimeSpan.FromSeconds(5), default);
        Assert.Equal("https_ok", result.Code); Assert.Equal("пользователь:пароль🔐", server.Authentication);
    }
    [Theory]
    [InlineData("http")] [InlineData("socks5")]
    public async Task RejectedProxyPasswordCannotBecomeSuccessfulHttps(string protocol)
    {
        await using var server = new ProxyServer(protocol, true);
        var request = Request(server.Port, true); request.Options.ProxyPassword = "wrong-test-password";
        using var handler = ProxyDiagnostics.CreateHandler(request, protocol);
        var result = await ProxyDiagnostics.SendAsync(handler, protocol, new Uri("https://fixture.invalid/"), TimeSpan.FromSeconds(5), default);
        Assert.Equal("proxy_tunnel_failed", result.Code); Assert.Empty(server.Request);
    }
    [Fact]
    public async Task RedirectIsReportedAndNotFollowed()
    {
        await using var server = new ProxyServer("http", false, "HTTP/1.1 302 Found\r\nLocation: https://must-not-contact.invalid/secret-token\r\nContent-Length: 0\r\n\r\n");
        using var handler = ProxyDiagnostics.CreateHandler(Request(server.Port, false), "http");
        handler.SslOptions.CertificateChainPolicy = FixtureTrust(server.Certificate);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == server.Certificate.Thumbprint;
        var result = await ProxyDiagnostics.SendAsync(handler, "http", new Uri("https://fixture.invalid/check"), TimeSpan.FromSeconds(5), default);
        Assert.Equal("http_status", result.Code); Assert.Equal(302, result.HttpStatus); Assert.Equal(1, server.Connections);
        Assert.DoesNotContain("secret-token", result.ToString());
    }
    [Fact]
    public async Task ResponseHeadersAreBounded()
    {
        await using var server = new ProxyServer("socks5", false, "HTTP/1.1 200 OK\r\nX-Huge: " + new string('a', 10000) + "\r\nContent-Length: 0\r\n\r\n");
        using var handler = ProxyDiagnostics.CreateHandler(Request(server.Port, false), "socks5");
        handler.SslOptions.CertificateChainPolicy = FixtureTrust(server.Certificate);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == server.Certificate.Thumbprint;
        // This verifies the header limit, not scheduling/TLS speed on a loaded VM.
        // Timeout behavior has its own test below with an intentionally stalled server.
        handler.ConnectTimeout = TimeSpan.FromSeconds(30);
        var result = await ProxyDiagnostics.SendAsync(handler, "socks5", new Uri("https://fixture.invalid/"), TimeSpan.FromSeconds(30), default);
        Assert.Equal("connection_failed", result.Code);
        Assert.Contains("GET / HTTP/1.1", server.Request);
    }
    [Fact]
    public async Task TimeoutAndCallerCancellationHaveDifferentResults()
    {
        await using var server = new ProxyServer("http", false, stall: true);
        using var handler = ProxyDiagnostics.CreateHandler(Request(server.Port, false), "http");
        var timeout = await ProxyDiagnostics.SendAsync(handler, "http", new Uri("https://fixture.invalid/"), TimeSpan.FromMilliseconds(200), default);
        Assert.Equal("timeout", timeout.Code);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProxyDiagnostics.SendAsync(handler, "http", new Uri("https://fixture.invalid/"), TimeSpan.FromSeconds(5), cancelled.Token));
    }
    [Fact]
    public async Task ClosedProxyNeverFallsBackToDirectInternet()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        using var handler = ProxyDiagnostics.CreateHandler(Request(port, false), "http");
        var endpoints = new List<DnsEndPoint>();
        var connect = handler.ConnectCallback!;
        handler.ConnectCallback = (context, token) =>
        {
            endpoints.Add(context.DnsEndPoint);
            return connect(context, token);
        };
        // Windows может завершить попытку к закрытому loopback-порту как отказом,
        // так и тайм-аутом. Здесь проверяется отсутствие обхода прокси: ни одного
        // внешнего адреса в ConnectCallback и ни одного успешного HTTP-ответа.
        var result = await ProxyDiagnostics.SendAsync(handler, "http", new Uri("https://must-not-resolve.invalid/"), TimeSpan.FromSeconds(10), default);
        Assert.Contains(result.Code, new[] { "connection_refused", "timeout" });
        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => { Assert.Equal("127.0.0.1", endpoint.Host); Assert.Equal(port, endpoint.Port); });
    }
    private static X509ChainPolicy FixtureTrust(X509Certificate2 root)
    {
        // Synthetic certificates must never depend on system root downloads.
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };
        policy.CustomTrustStore.Add(root);
        return policy;
    }

    private static StartRequest Request(int port, bool auth) => new()
    {
        ProxyPort = port, Options = new() { ProxyAuthentication = auth, ProxyUsername = "test-user", ProxyPassword = "test-password" }
    };

    // Только тест: настоящий локальный сокет обрабатывает протокол прокси и TLS.
    // Никаких соединений с Интернетом, рабочих хешей и серверов.
    private sealed class ProxyServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(15));
        private readonly Task serving;
        private readonly List<Task> clients = [];
        private readonly string acceptedCredentials;
        public X509Certificate2 Certificate { get; }
        public int Port { get; }
        public string Target { get; private set; } = "";
        public string Authentication { get; private set; } = "";
        public string Request { get; private set; } = "";
        public int Connections { get; private set; }
        public ProxyServer(string protocol, bool auth, string response = "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\n\r\n", bool stall = false, string acceptedCredentials = "test-user:test-password")
        {
            this.acceptedCredentials = acceptedCredentials;
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=fixture.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("fixture.invalid"); request.CertificateExtensions.Add(san.Build());
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            Certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
            listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            serving = ServeAsync(protocol, auth, response, stall);
        }
        private async Task ServeAsync(string protocol, bool auth, string response, bool stall)
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(lifetime.Token); Connections++;
                    clients.Add(HandleAsync(client, protocol, auth, response, stall));
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) when (lifetime.IsCancellationRequested) { }
        }
        private async Task HandleAsync(TcpClient client, string protocol, bool auth, string response, bool stall)
        {
            using (client)
            try
            {
                var stream = client.GetStream();
                if (stall) { await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token); return; }
                if (protocol == "socks5")
                {
                    var greeting = await ReadAsync(stream, 2); Assert.Equal(5, greeting[0]); await ReadAsync(stream, greeting[1]);
                    await stream.WriteAsync(new byte[] { 5, auth ? (byte)2 : (byte)0 }, lifetime.Token);
                    if (auth)
                    {
                        byte[] header = await ReadAsync(stream, 2); Assert.Equal(1, header[0]);
                        string user = Encoding.UTF8.GetString(await ReadAsync(stream, header[1]));
                        byte[] length = await ReadAsync(stream, 1); string password = Encoding.UTF8.GetString(await ReadAsync(stream, length[0]));
                        Authentication = user + ":" + password;
                        await stream.WriteAsync(new byte[] { 1, Authentication == acceptedCredentials ? (byte)0 : (byte)1 }, lifetime.Token);
                        if (Authentication != acceptedCredentials) return;
                    }
                    var command = await ReadAsync(stream, 4); Assert.Equal(new byte[] { 5, 1, 0, 3 }, command);
                    byte[] size = await ReadAsync(stream, 1); string host = Encoding.ASCII.GetString(await ReadAsync(stream, size[0]));
                    var port = await ReadAsync(stream, 2); Target = host + ":" + ((port[0] << 8) | port[1]);
                    await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, lifetime.Token);
                }
                else
                {
                    string connect = await ReadHeadersAsync(stream);
                    if (auth && !connect.Contains("Proxy-Authorization: Basic ", StringComparison.OrdinalIgnoreCase))
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"fixture\"\r\nContent-Length: 0\r\n\r\n"), lifetime.Token);
                        connect = await ReadHeadersAsync(stream);
                    }
                    Target = connect.Split(' ')[1];
                    if (auth)
                    {
                        var line = connect.Split("\r\n").Single(x => x.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
                        Authentication = Encoding.UTF8.GetString(Convert.FromBase64String(line.Split(' ')[2]));
                        if (Authentication != acceptedCredentials)
                        {
                            await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), lifetime.Token); return;
                        }
                    }
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), lifetime.Token);
                }
                using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, lifetime.Token);
                Request = await ReadHeadersAsync(tls);
                await tls.WriteAsync(Encoding.ASCII.GetBytes(response), lifetime.Token); await tls.FlushAsync(lifetime.Token);
            }
            catch (Exception error) when (error is IOException or AuthenticationException or OperationCanceledException or SocketException) { }
        }
        private async Task<byte[]> ReadAsync(Stream stream, int count)
        {
            byte[] data = new byte[count]; await stream.ReadExactlyAsync(data, lifetime.Token); return data;
        }
        private async Task<string> ReadHeadersAsync(Stream stream)
        {
            var text = new StringBuilder();
            while (text.Length < 16384)
            {
                text.Append((char)(await ReadAsync(stream, 1))[0]);
                if (text.Length >= 4 && text.ToString(text.Length - 4, 4) == "\r\n\r\n") return text.ToString();
            }
            throw new InvalidDataException();
        }
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel(); listener.Stop(); await serving; await Task.WhenAll(clients);
            lifetime.Dispose(); Certificate.Dispose();
        }
    }
}

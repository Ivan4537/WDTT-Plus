using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class ProxyDiagnostics
{
    public const string Target = "https://cp.cloudflare.com/generate_204";
    public static Uri TargetUri { get; } = new(Target);
    public static SocketsHttpHandler CreateMeasurementHandler(int port, string mode, bool authentication, string username, string password, string host = "127.0.0.1")
    {
        var active = new StartRequest { ProxyPort = port, Mode = mode, Options = new() { ProxyAuthentication = authentication, ProxyUsername = username, ProxyPassword = password } };
        if (mode is not ("auto" or "socks5" or "http")) throw new ArgumentException();
        RuntimeSettings.Validate(active.Options);
        return CreateHandler(active, active.Mode == "http" ? "http" : "socks5", host);
    }
    public static async Task<IReadOnlyList<ProbeResult>> CheckAsync(StartRequest active, CancellationToken token, string host = "127.0.0.1")
    {
        StartValidation.Validate(active);
        string[] protocols = active.Mode == "auto" ? ["socks5", "http"] : [active.Mode];
        return await Task.WhenAll(protocols.Select(protocol => RunAsync(active, protocol, token, host)));
    }
    private static async Task<ProbeResult> RunAsync(StartRequest active, string protocol, CancellationToken token, string host)
    {
        using var handler = CreateHandler(active, protocol, host);
        return await SendAsync(handler, protocol, new Uri(Target), TimeSpan.FromSeconds(10), token);
    }
    // Внутренние точки для теста реальных TCP/TLS-прокси; пользователь не может
    // задать обработчик, отключить TLS или выбрать другой адрес через RPC.
    internal static SocketsHttpHandler CreateHandler(StartRequest active, string protocol, string host = "127.0.0.1")
    {
        if (protocol is not ("socks5" or "http") || active.ProxyPort is < 1024 or > 65535 || host != "127.0.0.1" && !ProxyNetworking.PrivateAddress(host)) throw new ArgumentException();
        var proxy = new WebProxy(new Uri($"{protocol}://{host}:{active.ProxyPort}"), false);
        if (active.Options.ProxyAuthentication) proxy.Credentials = new NetworkCredential(active.Options.ProxyUsername, active.Options.ProxyPassword);
        return new SocketsHttpHandler
        {
            Proxy = proxy, UseProxy = true, UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxResponseHeadersLength = 8, MaxConnectionsPerServer = 4,
            ConnectCallback = async (context, token) =>
            {
                if (context.DnsEndPoint.Host != host || context.DnsEndPoint.Port != active.ProxyPort)
                    throw new IOException("Direct diagnostics connection prohibited");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(IPAddress.Parse(host), active.ProxyPort, token); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
        };
    }
    internal static async Task<ProbeResult> SendAsync(HttpMessageHandler handler, string protocol, Uri target, TimeSpan timeout, CancellationToken token)
    {
        if (target.Scheme != "https" || target.UserInfo.Length > 0) throw new ArgumentException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(timeout);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, target) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.UserAgent.ParseAdd("Tarvis/" + RuntimeContract.Version);
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            // Ответ сайта и URL перенаправления не читаются и не попадают в отчёт.
            return new(protocol, response.IsSuccessStatusCode ? "https_ok" : "http_status", Math.Min(clock.ElapsedMilliseconds, 10_000), (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new(protocol, "timeout", Math.Min(clock.ElapsedMilliseconds, 10_000)); }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException)
        { return new(protocol, NetworkFailure.Code(error), Math.Min(clock.ElapsedMilliseconds, 10_000)); }
    }
}

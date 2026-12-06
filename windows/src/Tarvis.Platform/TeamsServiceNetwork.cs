using System.Net;
using System.Security.Authentication;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class TeamsServiceNetwork
{
    public static Task<IReadOnlyList<TeamsServiceProbe>> CollectAsync(CancellationToken token = default) =>
        TeamsServiceDiagnostics.CollectAsync(HeadAsync, token);
    private static async Task<int> HeadAsync(string host, CancellationToken token)
    {
        if (host is not ("u.myteam.vmailru.net" or "calls.okcdn.ru")) throw new ArgumentException("Guest diagnostic host invalid");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token); limit.CancelAfter(TimeSpan.FromSeconds(4));
        var network = VkAccountNetwork.Select();
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ConnectCallback = async (context, ct) => await VkAccountNetwork.ConnectAsync(network, context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        using var request = new HttpRequestMessage(HttpMethod.Head, new Uri("https://" + host + "/"))
        { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.ConnectionClose = true;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!VkAccountNetwork.Same(network, VkAccountNetwork.Select())) throw new VkAccountException("NETWORK_CHANGED");
            return (int)response.StatusCode;
        }
        catch (HttpRequestException e)
        {
            for (Exception? nested = e; nested != null; nested = nested.InnerException)
                if (nested is VkAccountException issue) throw new VkAccountException(issue.Code);
            throw new VkAccountException(e.InnerException is AuthenticationException ? "TLS" : "NETWORK");
        }
    }
}

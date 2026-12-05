using System.Net.Http.Headers;
using System.Security.Cryptography;
using Tarvis.Protocol;

namespace Tarvis.Core;

// Bounded device-side execution. Targets are exact backend-supplied resources;
// the host never constructs OAuth/API operations or interprets service policy.
public sealed class BrowserResourceClient : IDisposable
{
    private readonly HttpClient http;
    private readonly string ledger;
    private readonly SemaphoreSlim serial = new(1, 1);
    public BrowserResourceClient(string ledger) : this(ledger, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { }
    internal BrowserResourceClient(string ledger, HttpMessageHandler handler)
    { this.ledger = ledger; http = new(handler) { Timeout = TimeSpan.FromSeconds(30) }; }
    public async Task<(int Status, byte[] Body)> SendAsync(RemoteBrowserResource resource, string context, string requestId, byte[] body, CancellationToken token)
    {
        if (!BrowserSession.ResourceTarget(resource) || body.Length is < 1 or > 32768) throw new InvalidDataException();
        await serial.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (resource.Once) BrowserSession.ClaimRequest(ledger, context, requestId);
            using var exchange = resource.Protected ? new ProtectedBrowserExchange(body) : null;
            using var request = new HttpRequestMessage(HttpMethod.Post, resource.Target);
            request.Content = new ByteArrayContent(exchange?.Request ?? body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(resource.Protected ? "application/json" : "application/x-www-form-urlencoded");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            byte[] raw = await ReadBoundedAsync(stream, 100000, token);
            // No redirect, retry, provider cookies, exception/body logs or TLS override.
            return ((int)response.StatusCode, exchange != null && response.IsSuccessStatusCode ? exchange.Response(raw) : raw);
        }
        finally { CryptographicOperations.ZeroMemory(body); serial.Release(); }
    }
    public static async Task<byte[]> ReadBoundedAsync(Stream source, int maximum, CancellationToken token)
    {
        using var output = new MemoryStream(); byte[] buffer = new byte[4096];
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer, token)) > 0)
            { if (output.Length + count > maximum) throw new InvalidDataException(); output.Write(buffer, 0, count); }
            return output.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }
    public void Dispose() => http.Dispose();
}

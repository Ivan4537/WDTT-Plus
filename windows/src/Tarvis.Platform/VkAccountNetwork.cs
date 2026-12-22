using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Platform;

// Account traffic is bound to the physical interface, including DNS. There is
// deliberately no system proxy, VPN/default-route or backend-relay fallback.
public sealed class VkAccountNetwork : IVkAccountNetwork
{
    public async Task<JsonElement> PostAsync(string endpoint, IReadOnlyDictionary<string, string> fields, CancellationToken token)
    {
        var uri = new Uri(endpoint);
        if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) throw new VkAccountException("VK_RESPONSE");
        if (!(uri.Host == "api.vk.ru" && uri.AbsolutePath.StartsWith("/method/", StringComparison.Ordinal)) &&
            VkAccountPolicy.Endpoint(endpoint) != endpoint) throw new VkAccountException("VK_RESPONSE");
        return await Request(async (client, ct) =>
        {
            using var content = new FormUrlEncodedContent(fields);
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content, Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            request.Headers.ConnectionClose = true;
            request.Headers.CacheControl = new() { NoStore = true };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new VkAccountException(response.StatusCode == HttpStatusCode.TooManyRequests ? "LIMITED" :
                response.StatusCode == HttpStatusCode.Unauthorized ? uri.Host == "api.vk.ru" ? "API_REFRESH_REQUIRED" : "SDK_401" : "NETWORK");
            byte[] body = await ReadAsync(response, 131072, ct);
            try { using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 20 }); return json.RootElement.Clone(); }
            finally { CryptographicOperations.ZeroMemory(body); }
        }, token, preserveCompletedSession: fields.GetValueOrDefault("method") == "auth.anonymLogin");
    }
    public async Task<string> AvatarAsync(string url, CancellationToken token)
    {
        if (!VkAvatarImage.TrustedUrl(url)) return "";
        var u = new Uri(url);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        return await Request(async (client, ct) =>
        {
            using var response = await client.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return "";
            byte[] bytes = await ReadAsync(response, 24000, ct);
            return VkAvatarImage.Valid(bytes) ? Convert.ToBase64String(bytes) : "";
        }, limit.Token);
    }
    private static async Task<T> Request<T>(Func<HttpClient, CancellationToken, Task<T>> action, CancellationToken token, bool preserveCompletedSession = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token); limit.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            Underlay network;
            try { network = Select(); }
            catch (VkAccountException e) when (e.Code == "NETWORK_REQUIRED")
            { throw new VkAccountException("NETWORK_REQUIRED", localGate: true); }
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                ConnectCallback = async (context, ct) => await ConnectAsync(network, context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct) };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
            var result = await action(client, limit.Token);
            // The complete SDK reply arrived over the already bound physical
            // socket and authenticated TLS. Save it before the next request
            // selects a new underlay; dropping it would strand a pending login.
            if (!preserveCompletedSession && !Same(network, Select())) throw new VkAccountException("NETWORK_CHANGED");
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new VkAccountException("TIMEOUT"); }
        catch (HttpRequestException e)
        {
            for (Exception? nested = e; nested != null; nested = nested.InnerException)
                if (nested is VkAccountException account) throw new VkAccountException(account.Code);
            throw new VkAccountException(e.InnerException is AuthenticationException ? "TLS" : "NETWORK");
        }
        catch (SocketException e) { throw new VkAccountException(e.SocketErrorCode == SocketError.AccessDenied ? "NETWORK_BLOCKED" : "NETWORK"); }
        catch (IOException) { throw new VkAccountException("NETWORK"); }
        catch (JsonException) { throw new VkAccountException("VK_RESPONSE"); }
    }
    internal static Underlay Select()
    {
        try { return UnderlaySelector.Select() ?? throw new VkAccountException("NETWORK_REQUIRED"); }
        catch (System.ComponentModel.Win32Exception) { throw new VkAccountException("NETWORK_REQUIRED"); }
    }
    internal static bool Same(Underlay a, Underlay b) => a.SameBinding(b) && a.AddressIdentity == b.AddressIdentity;
    internal static async Task<Stream> ConnectAsync(Underlay network, string host, int port, CancellationToken token)
    {
        if (!Same(network, Select())) throw new VkAccountException("NETWORK_CHANGED");
        var addresses = await ResolveAsync(network, host, token);
        foreach (var address in addresses.Take(8))
        {
            var socket = BoundSocket(network, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(new IPEndPoint(address, port), token); return new NetworkStream(socket, ownsSocket: true); }
            catch (SocketException e) { socket.Dispose(); if (e.SocketErrorCode == SocketError.AccessDenied) throw new VkAccountException("NETWORK_BLOCKED"); }
            catch { socket.Dispose(); throw; }
        }
        throw new VkAccountException("NETWORK");
    }
    private static Socket BoundSocket(Underlay network, SocketType type, ProtocolType protocol, AddressFamily family = AddressFamily.InterNetwork)
    {
        if (network.IPv4Index == 0) throw new VkAccountException("NETWORK_REQUIRED");
        if (family == AddressFamily.InterNetworkV6 && network.IPv6Index == 0) throw new VkAccountException("NETWORK_REQUIRED");
        var socket = new Socket(family, type, protocol);
        try
        {
            socket.SetSocketOption(family == AddressFamily.InterNetworkV6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP, (SocketOptionName)31,
                family == AddressFamily.InterNetworkV6 ? checked((int)network.IPv6Index) : IPAddress.HostToNetworkOrder(checked((int)network.IPv4Index)));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }
    private static async Task<IPAddress[]> ResolveAsync(Underlay network, string host, CancellationToken token)
    {
        if (IPAddress.TryParse(host, out _)) throw new VkAccountException("NETWORK_DNS");
        var labels = host.Split('.');
        if (host.Length > 253 || labels.Any(x => x.Length is < 1 or > 63 || x.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new VkAccountException("NETWORK_DNS");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var resolver = IPAddress.Parse(network.Dns);
        using var socket = BoundSocket(network, SocketType.Dgram, ProtocolType.Udp, resolver.AddressFamily);
        await socket.ConnectAsync(new IPEndPoint(resolver, 53), timeout.Token);
        byte[] query = new byte[host.Length + 18]; RandomNumberGenerator.Fill(query.AsSpan(0, 2));
        query[2] = 1; query[5] = 1; int offset = 12;
        foreach (string label in labels) { query[offset++] = (byte)label.Length; offset += Encoding.ASCII.GetBytes(label, query.AsSpan(offset)); }
        query[offset++] = 0; query[offset++] = 0; query[offset++] = 1; query[offset++] = 0; query[offset++] = 1;
        await socket.SendAsync(query.AsMemory(0, offset), SocketFlags.None, timeout.Token);
        byte[] result = new byte[4096]; int size = await socket.ReceiveAsync(result, SocketFlags.None, timeout.Token);
        if (size < 12 || result[0] != query[0] || result[1] != query[1] || (result[2] & 0x82) != 0x80 || (result[3] & 15) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(4)) != 1) throw new VkAccountException("NETWORK_DNS");
        int pos = 12;
        void Name()
        {
            for (int i = 0; i < 128; i++)
            {
                if (pos >= size) throw new VkAccountException("NETWORK_DNS");
                int n = result[pos++]; if (n == 0) return;
                if ((n & 192) == 192) { if (pos >= size) throw new VkAccountException("NETWORK_DNS"); pos++; return; }
                if (n > 63 || pos + n > size) throw new VkAccountException("NETWORK_DNS"); pos += n;
            }
            throw new VkAccountException("NETWORK_DNS");
        }
        Name(); pos += 4; var addresses = new List<IPAddress>();
        int count = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(6));
        for (int i = 0; i < count && i < 64; i++)
        {
            Name(); if (pos + 10 > size) throw new VkAccountException("NETWORK_DNS");
            int type = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(pos)), cls = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(pos + 2));
            int length = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(pos + 8)); pos += 10;
            if (pos + length > size) throw new VkAccountException("NETWORK_DNS");
            if (type == 1 && cls == 1 && length == 4)
            {
                var address = new IPAddress(result.AsSpan(pos, 4));
                if (!IPAddress.IsLoopback(address) && result[pos] is not (0 or 10 or 127) && result[pos] < 224 &&
                    !(result[pos] == 172 && result[pos + 1] is >= 16 and <= 31) && !(result[pos] == 192 && result[pos + 1] == 168) &&
                    !(result[pos] == 169 && result[pos + 1] == 254)) addresses.Add(address);
            }
            pos += length;
        }
        return addresses.Count > 0 ? addresses.Distinct().ToArray() : throw new VkAccountException("NETWORK_DNS");
    }
    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, int maximum, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > maximum) throw new VkAccountException("VK_RESPONSE");
        await using var stream = await response.Content.ReadAsStreamAsync(token); using var output = new MemoryStream();
        byte[] buffer = new byte[4096]; int n;
        while ((n = await stream.ReadAsync(buffer, token)) > 0) { if (output.Length + n > maximum) throw new VkAccountException("VK_RESPONSE"); output.Write(buffer, 0, n); }
        return output.ToArray();
    }
    public void Dispose() { }
}

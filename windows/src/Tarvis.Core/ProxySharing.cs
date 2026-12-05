using System.Text;
using Tarvis.Protocol;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace Tarvis.Core;

public sealed record ProxyShareOption(string Protocol, int Port, string Link, string TelegramLink, string Host = "127.0.0.1", string Name = "")
{
    public string Address => $"{Host}:{Port}";
    public bool Local => Host == "127.0.0.1";
    public override string ToString() => Protocol + " · " + Address;
}

public sealed record ProxyShareState(Guid InstanceId, long Generation, bool Authentication, bool CredentialsIncluded,
    IReadOnlyList<ProxyShareOption> Options, ProxyAccessDetails? Credentials = null);

// Retain only local proxy credentials from an acknowledged start in this window.
// Saved/edited profile fields cannot silently replace the running credentials.
public sealed class ProxySharing
{
    private Guid instance;
    private long generation;
    private string mode = "", username = "", password = "";
    private int port;
    private bool authentication;

    public void Remember(RpcRequest request, RpcResponse reply)
    {
        if (!reply.Ok) return;
        if (request.Operation == "disconnect") { Clear(); return; }
        if (request.Operation is not ("connect" or "connect_if_idle" or "connect_if_current") || request.Start is not { } start ||
            reply.Snapshot is not { } current || current.State is not ("connecting" or "proxy_ready") ||
            current.Slot != start.Slot || current.Mode != start.Mode || start.Mode is not ("auto" or "socks5" or "http")) return;
        RuntimeSettings.Validate(start.Options);
        instance = current.InstanceId; generation = current.Generation; mode = start.Mode; port = start.ProxyPort;
        authentication = start.Options.ProxyAuthentication;
        username = authentication ? start.Options.ProxyUsername : "";
        password = authentication ? start.Options.ProxyPassword : "";
    }

    public void RememberDetails(ProxyAccessDetails details, ServiceSnapshot current)
    {
        if (current.State != "proxy_ready" || current.InstanceId != details.InstanceId || current.Generation != details.Generation) return;
        var options = new RuntimeOptions { ProxyAuthentication = current.ProxyAuthentication, ProxyUsername = details.Username, ProxyPassword = details.Password };
        RuntimeSettings.Validate(options);
        instance = current.InstanceId; generation = current.Generation; mode = current.Mode; port = current.ProxyPort;
        authentication = current.ProxyAuthentication; username = details.Username; password = details.Password;
    }

    public ProxyShareState? Current(ServiceSnapshot? current, string profileName = "")
    {
        if (current != null && (current.InstanceId != instance || current.Generation != generation)) Clear();
        if (current is not { State: "proxy_ready", ProxyPort: >= 1024 and <= 65535 } || current.Mode is not ("auto" or "socks5" or "http") ||
            current.ProxyAccess is not ("device" or "lan" or "both") || ProxyNetworking.IncludesLan(current.ProxyAccess) &&
            (!current.ProxyAuthentication || !ProxyNetworking.PrivateAddress(current.ProxyLanAddress))) return null;
        bool known = current.InstanceId == instance && current.Generation == generation && current.Mode == mode &&
            current.ProxyPort == port && current.ProxyAuthentication == authentication;
        string user = known && authentication ? username : "", secret = known && authentication ? password : "";
        string credentials = user.Length > 0 && secret.Length > 0 ? Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(secret) + "@" : "";
        string[] protocols = current.Mode == "auto" ? ["socks5", "http"] : [current.Mode];
        var hosts = new List<string>();
        if (ProxyNetworking.IncludesDevice(current.ProxyAccess)) hosts.Add("127.0.0.1");
        if (ProxyNetworking.IncludesLan(current.ProxyAccess)) hosts.Add(current.ProxyLanAddress);
        var options = hosts.SelectMany(host => protocols.Select(protocol =>
        {
            string name = DisplayName(profileName, protocol);
            return new ProxyShareOption(protocol, current.ProxyPort,
                $"{protocol}://{credentials}{host}:{current.ProxyPort}#" + Uri.EscapeDataString(name), protocol == "socks5"
                    ? $"tg://socks?server={host}&port={current.ProxyPort}" + (credentials.Length > 0 ? "&user=" + Uri.EscapeDataString(user) + "&pass=" + Uri.EscapeDataString(secret) : "") : "", host, name);
        })).ToArray();
        return new(current.InstanceId, current.Generation, current.ProxyAuthentication, !current.ProxyAuthentication || credentials.Length > 0, options,
            known && authentication ? new(current.InstanceId, current.Generation, user, secret) : null);
    }

    private void Clear() { instance = Guid.Empty; generation = 0; mode = username = password = ""; port = 0; authentication = false; }

    public static string DisplayName(string profileName, string protocol)
    {
        string clean = string.Concat(profileName.EnumerateRunes().Where(value => !Rune.IsControl(value)).Take(96)).Trim();
        return "TARVIS" + (clean.Length > 0 ? " · " + clean : "") + " · " + (protocol == "socks5" ? "SOCKS5" : "HTTP");
    }

    public static string Content(ProxyShareOption option, bool telegram = false)
    {
        if (option.Protocol is not ("socks5" or "http") || option.Port is < 1024 or > 65535 ||
            !Uri.TryCreate(option.Link, UriKind.Absolute, out var uri) || uri.Scheme != option.Protocol || uri.Host != option.Host ||
            option.Host != "127.0.0.1" && !ProxyNetworking.PrivateAddress(option.Host) || uri.Port != option.Port ||
            uri.Query.Length > 0 || Uri.UnescapeDataString(uri.Fragment.TrimStart('#')) != option.Name || option.Name.Length > 256 ||
            option.Name.Any(char.IsControl) || uri.AbsolutePath is not ("" or "/") || Encoding.UTF8.GetByteCount(option.Link) > 4096)
            throw new ArgumentException("Invalid local proxy link");
        string content = option.Link;
        if (telegram)
        {
            if (option.Protocol != "socks5") throw new ArgumentException("Telegram requires SOCKS5");
            string expected = $"tg://socks?server={option.Host}&port={option.Port}";
            if (uri.UserInfo.Length > 0)
            {
                string[] pair = uri.UserInfo.Split(':', 2);
                if (pair.Length != 2) throw new ArgumentException("Invalid proxy credentials");
                expected += "&user=" + pair[0] + "&pass=" + pair[1];
            }
            if (option.TelegramLink != expected) throw new ArgumentException("Invalid Telegram proxy link");
            content = expected;
        }
        return content;
    }

    public static string CodeSvg(ProxyShareOption option, bool telegram = false)
    {
        string content = Content(option, telegram);
        var matrix = new QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, 0, 0,
            new Dictionary<EncodeHintType, object> { [EncodeHintType.CHARACTER_SET] = "UTF-8", [EncodeHintType.MARGIN] = 4 });
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {matrix.Width} {matrix.Height}\"><rect width=\"100%\" height=\"100%\" fill=\"white\"/><path fill=\"black\" d=\"");
        for (int y = 0; y < matrix.Height; y++) for (int x = 0; x < matrix.Width; x++)
            if (matrix[x, y]) svg.Append($"M{x} {y}h1v1h-1z");
        return svg.Append("\"/></svg>").ToString();
    }
}

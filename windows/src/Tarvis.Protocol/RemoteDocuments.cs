using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Protocol;

public sealed class RemoteDelivery
{
    public string Kind { get; init; } = "";
    public ConnectionSettings? Connection { get; init; }
    public string Binding { get; init; } = "";
    public long Revision { get; init; }
    public int MaxWorkers { get; init; }
    public string CapabilityKey { get; init; } = "";
    public string CapabilityUrl { get; init; } = "";
    public string CapabilityBinding { get; init; } = "";
    public string ContinuationKey { get; init; } = "";
    public string ContinuationUrl { get; init; } = "";
    public long ContinuationExpires { get; init; }
    public RemoteAccessStatus? InitialStatus { get; init; }
    public CachedRemoteAction? CachedAction { get; init; }
    public RemoteProfileExchange? Exchange { get; init; }
    public override string ToString() => "RemoteDelivery [protected]";
}

public static partial class RemoteDocuments
{
    public const int MaxResponseBytes = 32 * 1024;
    public const string TrustedHost = "wdttplus.ru";
    public static bool Opaque(string value) => Regex.IsMatch(value, "\\A[A-Za-z0-9_-]{24,256}\\z");
    public static bool TrustedOrigin(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" &&
        uri.Host.Equals(TrustedHost, StringComparison.OrdinalIgnoreCase) && uri.UserInfo.Length == 0 && uri.Port == 443;
    public static bool ServiceUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && TrustedOrigin(uri) && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    public static Uri DocumentLink(string value)
    {
        if (value.Length > 2048 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || !TrustedOrigin(uri) || uri.Fragment.Length != 0 ||
            (uri.Query.Length != 0 && !Regex.IsMatch(uri.Query, "\\A\\?open=[0-9]{1,20}\\z"))) throw new FormatException("Untrusted document URL");
        string path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (!Regex.IsMatch(path, "\\A/c/[A-Za-z0-9_-]{6,64}\\z")) throw new FormatException("Invalid document URL");
        return new Uri($"https://{TrustedHost}{path}");
    }
    // The browser may hand a trusted document URL to the registered wdtt scheme.
    // Only navigation is decoded here; capability/token contents stay opaque.
    public static Uri ActivationDocument(string value)
    {
        if (value.Length > 4096 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) throw new FormatException();
        if (uri.Scheme == "https") return DocumentLink(value);
        if (uri.Scheme != "wdtt" || uri.Host != "return" || uri.UserInfo.Length != 0 || uri.Port != -1 ||
            uri.AbsolutePath is not ("" or "/") || uri.Fragment.Length != 0 || !uri.Query.StartsWith("?document=", StringComparison.Ordinal) ||
            uri.Query.Contains('&') || Regex.IsMatch(uri.Query, "%(?![0-9A-Fa-f]{2})")) throw new FormatException();
        return DocumentLink(Uri.UnescapeDataString(uri.Query[10..]));
    }
    public static RemoteDelivery Parse(string body)
    {
        if (Encoding.UTF8.GetByteCount(body) > MaxResponseBytes) throw new FormatException("Remote document too large");
        using var document = ParseJson(body);
        var root = document.RootElement;
        if (Integer(root, "version") != 1) throw new FormatException("Remote document version");
        string kind = Text(root, "type");
        if (kind is not ("base" or "update" or "attachment")) throw new FormatException("Remote document kind");
        string raw = Text(root, "document"), binding = Text(root, "binding");
        if (!Opaque(binding)) binding = "";
        ConnectionSettings? connection = null;
        if (kind != "attachment") connection = ConnectionLink.Parse(raw, true, kind == "update");
        if (kind == "base" && connection?.Hashes.Length > 0) throw new FormatException("Base document cannot contain auxiliary values");
        if (kind == "update" && (binding.Length == 0 || root.TryGetProperty("continuation", out _))) throw new FormatException("Unbound update");
        root.TryGetProperty("access", out var access);
        string accessKey = Text(access, "key"), accessUrl = Text(access, "url"), accessBinding = Text(access, "binding");
        bool available = Boolean(access, "available") && Opaque(accessKey) && ServiceUrl(accessUrl) && Opaque(accessBinding);
        if (kind != "base" && available && binding.Length > 0 && accessBinding != binding) throw new FormatException("Capability binding mismatch");
        root.TryGetProperty("continuation", out var continuation);
        string key = Text(continuation, "key"), url = Text(continuation, "url");
        bool canContinue = Boolean(continuation, "available") && Opaque(key) && ServiceUrl(url);
        if (kind == "attachment" && (raw.Length != 0 || binding.Length == 0 || !available || !canContinue || accessBinding != binding)) throw new FormatException("Invalid attachment");
        root.TryGetProperty("limits", out var limits);
        long workers = Integer(limits, "workers");
        return new()
        {
            Kind = kind, Connection = connection, Binding = binding, Revision = Math.Max(0, Integer(root, "profile_revision")),
            MaxWorkers = workers is >= 9 and <= 108 && workers % 9 == 0 ? (int)workers : 0,
            CapabilityKey = available ? accessKey : "", CapabilityUrl = available ? accessUrl : "", CapabilityBinding = available ? accessBinding : "",
            ContinuationKey = canContinue ? key : "", ContinuationUrl = canContinue ? url : "", ContinuationExpires = Integer(continuation, "expires"),
            InitialStatus = available && access.TryGetProperty("status", out var status) ? ParseStatus(status, nested: true) : null,
            CachedAction = available ? CachedAction(access) : access.ValueKind == JsonValueKind.Object ? new() : null,
            Exchange = available ? Exchange(access) : access.ValueKind == JsonValueKind.Object ? new() : null
        };
    }
    internal static string Text(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
    internal static long Integer(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long result) ? result : 0;
    internal static bool Boolean(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

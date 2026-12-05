using System.Text;
using System.Text.Json;

namespace Tarvis.Protocol;

public sealed class RemoteAccessStatus
{
    public bool AllowConnect { get; init; }
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string Detail { get; init; } = "";
    public string DetailLabel { get; init; } = "";
    public string DetailValue { get; init; } = "";
    public string Severity { get; init; } = "";
    public string ActionLabel { get; init; } = "";
    public bool ActionAvailable { get; init; }
    public bool? ContinuationAvailable { get; init; }
    public long ContinuationExpires { get; init; }
    public long Revision { get; init; }
    public string UpdateDocument { get; init; } = "";
    public CachedRemoteAction? CachedAction { get; init; }
    public RemoteProfileExchange? Exchange { get; init; }
    public override string ToString() => "RemoteAccessStatus [protected]";
}

public sealed class RemoteLaunch
{
    public string Url { get; init; } = "";
    public string Fallback { get; init; } = "";
    public string CompletionKey { get; init; } = "";
    public string CompletionUrl { get; init; } = "";
    public long CompletionExpires { get; init; }
    public RemoteBrowserView? Browser { get; init; }
    public string EmbeddedUrl { get; init; } = "";
    public string EmbeddedFallback { get; init; } = "";
    public override string ToString() => "RemoteLaunch [protected]";
}

public sealed class RemoteFailurePresentation
{
    public string Message { get; init; } = "";
    public string Label { get; init; } = "";
    public RemoteLaunch? Action { get; init; }
    public override string ToString() => "RemoteFailurePresentation [protected]";
}

public static partial class RemoteDocuments
{
    internal static JsonDocument ParseJson(string body)
    {
        if (Encoding.UTF8.GetByteCount(body) > MaxResponseBytes) throw new FormatException("Remote response too large");
        var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
        try { Unique(doc.RootElement); return doc; } catch { doc.Dispose(); throw; }
    }
    private static void Unique(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in root.EnumerateObject()) { if (!keys.Add(field.Name)) throw new FormatException("Duplicate field"); Unique(field.Value); }
        }
        else if (root.ValueKind == JsonValueKind.Array) foreach (var item in root.EnumerateArray()) Unique(item);
    }
    public static bool ExternalUrl(string value) => value.Length is > 0 and <= 4096 && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Port == 443 && uri.Host.Length > 0;
    public static RemoteAccessStatus ParseStatus(string body)
    { using var doc = ParseJson(body); return ParseStatus(doc.RootElement, false); }
    private static RemoteAccessStatus ParseStatus(JsonElement root, bool nested)
    {
        if (!nested && Integer(root, "version") != 1 || !root.TryGetProperty("allow_connect", out var allow) || allow.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new FormatException("Missing access decision");
        root.TryGetProperty("profile", out var profile); root.TryGetProperty("continuation", out var continuation);
        root.TryGetProperty("action", out var action); root.TryGetProperty("detail", out var detail);
        string update = ""; long revision = Integer(profile, "revision");
        if (Boolean(profile, "update_available"))
        {
            if (revision <= 0) throw new FormatException("Missing update revision");
            update = DocumentLink(Text(profile, "document")).AbsoluteUri;
        }
        string detailLabel = Presentation(detail, "label", 80), detailValue = Presentation(detail, "value", 120);
        string severity = Text(root, "severity") switch { "normal" => "normal", "warning" => "warning", "error" => "error", _ => "" };
        return new() { AllowConnect = allow.GetBoolean(), Title = Presentation(root, "title", 120), Message = Presentation(root, "message", 400),
            Detail = string.Join(" ", new[] { detailLabel, detailValue }.Where(x => x.Length > 0)),
            DetailLabel = detailLabel, DetailValue = detailValue, Severity = severity,
            ActionAvailable = Boolean(action, "available"), ActionLabel = Presentation(action, "label", 80),
            ContinuationAvailable = continuation.ValueKind == JsonValueKind.Object && continuation.TryGetProperty("available", out var available) ?
                available.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new FormatException() } : null,
            ContinuationExpires = Math.Max(0, Integer(continuation, "expires")), Revision = Math.Max(0, revision), UpdateDocument = update,
            CachedAction = CachedAction(root), Exchange = Exchange(root) };
    }
    public static RemoteLaunch ParseLaunch(string body)
    { using var doc = ParseJson(body); return ParseLaunch(doc.RootElement); }
    private static RemoteLaunch ParseLaunch(JsonElement root)
    {
        string primary = Text(root, "url"), fallback = Text(root, "fallback");
        if (!ExternalUrl(primary) || fallback.Length > 0 && !ExternalUrl(fallback)) throw new FormatException("Unsafe launch target");
        string key = "", url = ""; long expires = 0;
        if (root.TryGetProperty("completion", out var completion))
        {
            key = Text(completion, "key"); url = Text(completion, "url"); expires = Integer(completion, "expires");
            if (!Opaque(key) || !ServiceUrl(url) || expires <= 0) throw new FormatException("Invalid completion capability");
        }
        string embeddedUrl = "", embeddedFallback = "";
        if (root.TryGetProperty("embedded", out var embedded))
        {
            embeddedUrl = Text(embedded, "url"); embeddedFallback = Text(embedded, "fallback");
            if (!ExternalUrl(embeddedUrl) || embeddedFallback.Length > 0 && !ExternalUrl(embeddedFallback)) throw new FormatException("Unsafe embedded target");
        }
        return new() { Url = primary, Fallback = fallback, CompletionKey = key, CompletionUrl = url, CompletionExpires = expires,
            EmbeddedUrl = embeddedUrl, EmbeddedFallback = embeddedFallback, Browser = BrowserView(root) };
    }
    public static (string State, string Document) ParseCompletion(string body)
    {
        using var doc = ParseJson(body); var root = doc.RootElement;
        if (Integer(root, "version") != 1) throw new FormatException();
        return Text(root, "state") switch {
            "pending" => ("pending", ""), "unavailable" => ("unavailable", ""),
            "ready" => ("ready", DocumentLink(Text(root, "document")).AbsoluteUri), _ => throw new FormatException()
        };
    }
    public static RemoteFailurePresentation ParseFailure(string body)
    {
        using var doc = ParseJson(body); var root = doc.RootElement;
        string message = root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object ? Presentation(detail, "message", 600) : Presentation(root, "detail", 600);
        RemoteLaunch? action = null; string label = "";
        if (root.TryGetProperty("action", out var source) && Boolean(source, "available"))
        { label = Presentation(source, "label", 120); if (label.Length > 0) action = ParseLaunch(source); }
        return new() { Message = message, Label = label, Action = action };
    }
    private static string Presentation(JsonElement root, string name, int max, bool multiline = false)
    {
        string value = Text(root, name);
        value = new string(value.Where(c => !char.IsControl(c) || multiline && c is '\r' or '\n').Take(max).ToArray());
        return multiline ? value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : value;
    }
}

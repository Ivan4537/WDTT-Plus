using System.Text.Json;

namespace Tarvis.Protocol;

// Execution hints for a server-owned page. They grant no profile rights.
public sealed class RemoteBrowserView
{
    public string Url { get; init; } = "";
    public string Source { get; init; } = "";
    public string Context { get; init; } = "";
    public string Title { get; init; } = "";
    public IReadOnlyList<string> Callbacks { get; init; } = [];
    public IReadOnlyList<RemoteBrowserResource> Resources { get; init; } = [];
    public RemoteBrowserView? Compatible { get; init; }
    public override string ToString() => "RemoteBrowserView [protected]";
}

public sealed class RemoteBrowserResource
{
    public string Url { get; init; } = "";
    public string Target { get; init; } = "";
    public bool Protected { get; init; }
    public bool Once { get; init; }
    public override string ToString() => "RemoteBrowserResource [protected]";
}

public static partial class RemoteDocuments
{
    private static RemoteBrowserView? BrowserView(JsonElement root)
    {
        if (!root.TryGetProperty("browser", out var view)) return null;
        return ParseBrowserView(view, false);
    }

    private static RemoteBrowserView ParseBrowserView(JsonElement view, bool nested)
    {
        string url = Text(view, "url"), source = Text(view, "source"), context = Text(view, "context");
        if (!ExternalUrl(url) || !ServiceUrl(source) || !Opaque(context)) throw new FormatException("Invalid browser presentation");
        List<string> callbacks = [];
        if (view.TryGetProperty("callbacks", out var targets))
        {
            if (targets.ValueKind != JsonValueKind.Array || targets.GetArrayLength() > 4) throw new FormatException();
            foreach (var value in targets.EnumerateArray())
            {
                string target = value.GetString() ?? "";
                if (!BrowserCallbackTarget(target)) throw new FormatException("Invalid browser callback");
                callbacks.Add(target);
            }
        }
        List<RemoteBrowserResource> resources = [];
        if (view.TryGetProperty("resources", out var entries))
        {
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 8) throw new FormatException();
            foreach (var entry in entries.EnumerateArray())
            {
                string local = Text(entry, "url"), target = Text(entry, "target");
                if (!ServiceUrl(local) || !ExternalUrl(target) || resources.Any(r => r.Url == local)) throw new FormatException("Invalid browser resource");
                bool protect = Boolean(entry, "protected"), once = Boolean(entry, "once");
                if (protect && !ServiceUrl(target)) throw new FormatException("Invalid protected browser resource");
                resources.Add(new() { Url = local, Target = target, Protected = protect, Once = once });
            }
        }
        RemoteBrowserView? compatible = null;
        if (view.TryGetProperty("compatible", out var next))
        {
            if (nested) throw new FormatException("Too many browser alternatives");
            compatible = ParseBrowserView(next, true);
        }
        return new() { Url = url, Source = source, Context = context, Title = Presentation(view, "title", 120),
            Callbacks = callbacks, Resources = resources, Compatible = compatible };
    }

    private static bool BrowserCallbackTarget(string raw) => raw.Length is > 0 and <= 512 && !raw.Any(char.IsControl) &&
        Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 &&
        uri.IsDefaultPort && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.AbsolutePath.Length > 0 &&
        uri.Scheme is not ("http" or "file" or "data" or "javascript" or "about");
}

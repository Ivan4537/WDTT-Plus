using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Protocol;

// Execution data for one device-bound profile. Payload and tokens have no local meaning.
public sealed class CachedRemoteAction
{
    public bool Available { get; init; }
    public string Payload { get; init; } = "";
    public string Url { get; init; } = "";
    public string Fallback { get; init; } = "";
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string Label { get; init; } = "";
    public string ClipboardLabel { get; init; } = "";
    public string CopiedMessage { get; init; } = "";
    public string FailedMessage { get; init; } = "";
    public string HelpTitle { get; init; } = "";
    public string HelpIntro { get; init; } = "";
    public string HelpSteps { get; init; } = "";
    public override string ToString() => "CachedRemoteAction [protected]";
}

public sealed class RemoteProfileExchange
{
    public bool SubmitAvailable { get; init; }
    public string SubmitToken { get; init; } = "";
    public bool ActionAvailable { get; init; }
    public string ActionToken { get; init; } = "";
    public string Label { get; init; } = "";
    public string Message { get; init; } = "";
    public string Help { get; init; } = "";
    public override string ToString() => "RemoteProfileExchange [protected]";
}

public static partial class RemoteDocuments
{
    public static bool OpaquePayload(string value) => Regex.IsMatch(value, "\\A[A-Za-z0-9._-]{24,512}\\z");
    public static bool Usable(CachedRemoteAction action) => action.Available && OpaquePayload(action.Payload) &&
        ExternalUrl(action.Url) && (action.Fallback.Length == 0 || ExternalUrl(action.Fallback)) && action.Label.Length > 0;
    private static CachedRemoteAction? CachedAction(JsonElement root) => root.TryGetProperty("cached_action", out var source) ? ParseCachedAction(source) : null;
    private static RemoteProfileExchange? Exchange(JsonElement root) => root.TryGetProperty("exchange", out var source) ? ParseExchange(source) : null;
    private static CachedRemoteAction ParseCachedAction(JsonElement source)
    {
        if (!Boolean(source, "available")) return new();
        var action = new CachedRemoteAction {
            Available = true, Payload = Text(source, "payload"), Url = Text(source, "url"), Fallback = Text(source, "fallback"),
            Title = Presentation(source, "title", 120), Message = Presentation(source, "message", 600), Label = Presentation(source, "label", 120),
            ClipboardLabel = Presentation(source, "clipboard_label", 120), CopiedMessage = Presentation(source, "copied_message", 240),
            FailedMessage = Presentation(source, "failed_message", 240), HelpTitle = Presentation(source, "help_title", 120),
            HelpIntro = Presentation(source, "help_intro", 600, multiline: true), HelpSteps = Presentation(source, "help_steps", 1200, multiline: true)
        };
        if (!Usable(action)) throw new FormatException("Invalid cached action");
        return action;
    }
    private static RemoteProfileExchange ParseExchange(JsonElement source)
    {
        if (source.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid profile exchange");
        source.TryGetProperty("submit", out var submit); source.TryGetProperty("action", out var action);
        bool canSubmit = Boolean(submit, "available"), canAct = Boolean(action, "available");
        string submitToken = Text(submit, "token"), actionToken = Text(action, "token"), label = Presentation(action, "label", 80);
        if (canSubmit && !Opaque(submitToken) || canAct && (!Opaque(actionToken) || label.Length == 0)) throw new FormatException("Invalid exchange permission");
        return new() { SubmitAvailable = canSubmit, SubmitToken = canSubmit ? submitToken : "", ActionAvailable = canAct,
            ActionToken = canAct ? actionToken : "", Label = label, Message = Presentation(action, "message", 300),
            Help = Presentation(action, "help", 600, multiline: true) };
    }
    public static RemoteProfileExchange ParseExchangeResult(string body)
    {
        using var doc = ParseJson(body); var root = doc.RootElement;
        if (Integer(root, "version") != 1 || !root.TryGetProperty("exchange", out var source)) throw new FormatException("Missing exchange response");
        return ParseExchange(source);
    }
    public static string ParseActionDocument(string body)
    {
        using var doc = ParseJson(body); var root = doc.RootElement;
        if (Integer(root, "version") != 1) throw new FormatException();
        return DocumentLink(Text(root, "document")).AbsoluteUri;
    }
}

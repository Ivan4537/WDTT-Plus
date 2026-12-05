using Tarvis.Protocol;

namespace Tarvis.Core;

// Presentation only: neither text nor color changes the authoritative access decision.
public sealed record ManagedAccessPresentation(string Title, string Message, string DetailLabel,
    string DetailValue, string Detail, string Severity)
{
    public static ManagedAccessPresentation Create(Profile profile, RemoteAccessStatus status)
    {
        var clean = ManagedProfiles.Redaction(profile);
        string Text(string value) => clean.CleanPresentation(value).Trim();
        string title = Text(status.Title);
        if (title.Length == 0) title = status.AllowConnect ? "Доступ разрешён" : "Подключение недоступно";
        string message = Text(status.Message);
        if (message == title) message = "";
        string label = Text(status.DetailLabel), value = Text(status.DetailValue);
        string detail = label.Length > 0 || value.Length > 0
            ? string.Join(": ", new[] { label, value }.Where(x => x.Length > 0)) : Text(status.Detail);
        if (detail == title || detail == message) { label = value = detail = ""; }
        string severity = status.Severity is "normal" or "warning" or "error" ? status.Severity
            : status.AllowConnect ? "normal" : "error";
        return new(title, message, label, value, detail, severity);
    }
}

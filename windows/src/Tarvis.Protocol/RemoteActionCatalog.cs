namespace Tarvis.Protocol;

public sealed record RemoteActionChoice(string Label, string Value);
public sealed record RemoteActionForm(string Token, string SubmitUrl, string Title, string Message,
    IReadOnlyList<RemoteActionChoice> Choices, string InputLabel, string InputSuffix, string InitialValue,
    long Minimum, long Maximum, int MaxCharacters, string SupportingText, string InvalidText,
    string SubmitLabel, string BusyLabel, string FailureMessage, string FallbackLabel)
{
    // Формат непрозрачен: точки допустимы, содержимое и сегменты не разбираются.
    public static bool ValidToken(string value) => value.Length is >= 24 and <= 256 &&
        value.All(x => x is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
    public bool ValidValue(string value) => value.Length is > 0 and <= 12 && value.Length <= MaxCharacters &&
        value.All(x => x is >= '0' and <= '9') && long.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out long number) && number >= Minimum && number <= Maximum;
    public override string ToString() => "RemoteActionForm [protected]";
}

public sealed record RemoteOptionalAction(string Placement, string Title, string Message, string Label, string Url, string Fallback, bool ButtonVisible)
{
    public RemoteActionForm? Form { get; init; }
    public string DetailsPlacement { get; init; } = "";
    public override string ToString() => "RemoteOptionalAction [protected]";
}
public static partial class RemoteDocuments
{
    public static IReadOnlyList<RemoteOptionalAction> ParseCatalog(string body)
    {
        using var doc = ParseJson(body); var root = doc.RootElement;
        if (Integer(root, "version") != 1 || !root.TryGetProperty("actions", out var actions) || actions.ValueKind != System.Text.Json.JsonValueKind.Object) throw new FormatException();
        var result = new List<RemoteOptionalAction>();
        foreach (string placement in new[] { "tunnel", "profile", "about" })
        {
            if (!actions.TryGetProperty(placement, out var action)) continue;
            string title = Presentation(action, "title", 120), message = Presentation(action, "message", 800), label = Presentation(action, "label", 120);
            string url = Text(action, "url"), fallback = Text(action, "fallback");
            if (title.Length == 0 || message.Length == 0 || label.Length == 0 || !ExternalUrl(url) || fallback.Length > 0 && !ExternalUrl(fallback)) throw new FormatException();
            bool button = !action.TryGetProperty("compact_button_visible", out var visible) || visible.ValueKind != System.Text.Json.JsonValueKind.False;
            RemoteActionForm? form = null;
            if (action.TryGetProperty("form", out var supplied))
                try { form = ParseActionForm(supplied); } catch (FormatException) { } // Старый клиентский путь остаётся доступным.
            string details = action.TryGetProperty("details_placement", out var destination) && destination.ValueKind == System.Text.Json.JsonValueKind.String
                ? destination.GetString() ?? "" : "";
            result.Add(new(placement, title, message, label, url, fallback, button) { Form = form,
                DetailsPlacement = details is "tunnel" or "about" ? details : "" });
        }
        return result;
    }

    private static RemoteActionForm ParseActionForm(System.Text.Json.JsonElement item)
    {
        if (item.ValueKind != System.Text.Json.JsonValueKind.Object) throw new FormatException();
        string token = item.TryGetProperty("token", out var suppliedToken) && suppliedToken.ValueKind == System.Text.Json.JsonValueKind.String ? suppliedToken.GetString()! : "";
        string submit = Text(item, "submit_url");
        long Number(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt64(out long number) ? number : throw new FormatException();
        long minimum = Number("minimum"), maximum = Number("maximum"), length = Number("max_characters");
        if (!RemoteActionForm.ValidToken(token) || !ServiceUrl(submit) || minimum < 0 || maximum < minimum || maximum > 1_000_000_000 || length is < 1 or > 12 ||
            !item.TryGetProperty("choices", out var choices) || choices.ValueKind != System.Text.Json.JsonValueKind.Array || choices.GetArrayLength() is < 1 or > 8) throw new FormatException();
        var entries = choices.EnumerateArray().Select(x => new RemoteActionChoice(Presentation(x, "label", 40), Text(x, "value"))).ToArray();
        string Required(string key, int size)
        {
            string value = Presentation(item, key, size); return value.Length > 0 ? value : throw new FormatException();
        }
        var form = new RemoteActionForm(token, submit, Required("title", 120), Required("message", 600), entries,
            Required("input_label", 80), Presentation(item, "input_suffix", 16), Text(item, "initial_value"), minimum, maximum, (int)length,
            Required("supporting_text", 160), Required("invalid_text", 160), Required("submit_label", 120), Required("busy_label", 80), Required("failure_message", 240), Required("fallback_label", 80));
        if (!form.ValidValue(form.InitialValue) || entries.Any(x => x.Label.Length == 0 || !form.ValidValue(x.Value))) throw new FormatException();
        return form;
    }

    public static RemoteLaunch ParseActionResult(string body)
    {
        using var doc = ParseJson(body);
        if (Integer(doc.RootElement, "version") != 1) throw new FormatException();
        return ParseLaunch(body);
    }
}

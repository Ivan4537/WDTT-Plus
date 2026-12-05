using System.Text.RegularExpressions;

namespace Tarvis.Core;

public sealed record ProfileNameLabel(string Text, string? CountryCode);

public static class ProfileNamePresentation
{
    // Regional-indicator flag pairs are not rendered as flags by Windows'
    // default emoji font. Keep the saved name intact and decorate the UI.
    private static readonly Regex Flags = new(@"(?:\uD83C[\uDDE6-\uDDFF]){2}", RegexOptions.CultureInvariant);
    public static ProfileNameLabel Parse(string name)
    {
        string? country = null;
        bool leading = Flags.IsMatch(name.TrimStart()) && Flags.Match(name.TrimStart()).Index == 0;
        string text = Flags.Replace(name, match => {
            country ??= string.Concat((char)('a' + match.Value[1] - '\uDDE6'), (char)('a' + match.Value[3] - '\uDDE6'));
            return "";
        }).Trim();
        if (leading) text = text.TrimStart('|', '·', '—', '-', ' ').TrimStart();
        return new(text.Length == 0 && country != null ? country.ToUpperInvariant() : text, country);
    }
}

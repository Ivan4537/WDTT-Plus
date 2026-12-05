using System.Text.RegularExpressions;

namespace Tarvis.Core;

public static class PresentationText
{
    // Older cached documents lost line breaks between numbered steps.
    // Restore only the display boundaries; execution data is never interpreted.
    public static IReadOnlyList<string> Blocks(string text, bool numbered = false)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (numbered && Regex.IsMatch(text, @"\A\s*1[.)]\s"))
            text = Regex.Replace(text, @"(?<=[.!?])[ \t]*(?=(?:[2-9]|1[0-9]|20)[.)][ \t]+)", "\n\n");
        return text.Split(['\n', '\u2028', '\u2029'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }
}

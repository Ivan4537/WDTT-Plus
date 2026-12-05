using System.Text.RegularExpressions;

namespace Tarvis.Core;

public sealed class Redactor(IEnumerable<string> secrets)
{
    private readonly string[] values = secrets.Where(x => !string.IsNullOrEmpty(x)).SelectMany(x => new[] { x, Uri.EscapeDataString(x), Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(x)) }).Distinct().OrderByDescending(x => x.Length).ToArray();
    public string Clean(string input) => Clean(input, false, 800);
    public string CleanPresentation(string input) => Clean(input, true, 2400);
    private string Clean(string input, bool multiline, int limit)
    {
        // Reject complete protocol/credential-bearing lines before truncation.
        if (Regex.IsMatch(input, "(?i)PrivateKey|PresharedKey|START_CONFIG|CAPTCHA\\||CAPTCHA_SOLVE|CAPTCHA_REQUIRED|CAPTCHA_WEBVIEW|HASH_CHECK_START|HASH_CHECK\\||BEGIN .*PRIVATE KEY")) return "[protected protocol event]";
        foreach (string secret in values) input = input.Replace(secret, "[redacted]", StringComparison.Ordinal);
        input = Regex.Replace(input, "(?i)(https?://|wdtt://)\\S+", "[url]");
        input = Regex.Replace(input, "(?i)(password|secret|token|capability|authorization|access_key|private_key)\\s*[=:]\\s*[^\\s,;]+", "$1=[redacted]");
        input = new string(input.Where(c => !char.IsControl(c) || c == '\t' || multiline && c is '\r' or '\n').ToArray());
        if (multiline) input = input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return input[..Math.Min(input.Length, limit)];
    }
}

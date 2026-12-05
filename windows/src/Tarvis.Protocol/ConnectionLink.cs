using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Tarvis.Protocol;

// Never use a positional record for secret-bearing data: generated ToString leaks.
public sealed class ConnectionSettings
{
    public string Host { get; set; } = "";
    public int DtlsPort { get; set; } = 56000;
    public int WgPort { get; set; } = 56001;
    public int LocalPort { get; set; } = 9000;
    public string Password { get; set; } = "";
    public string Hashes { get; set; } = "";
    public string Name { get; set; } = "";
    public int MaxWorkers { get; set; }
    public override string ToString() => "ConnectionSettings [protected]";
}

public static class VkHashes
{
    public static string Extract(string input)
    {
        var value = input.Trim().Trim('<', '>', '"', '\'');
        int marker = value.IndexOf("/call/join/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0) value = value[(marker + 11)..];
        else if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "";
        int stop = value.IndexOfAny(['?', '#', '/']);
        int space = value.ToList().FindIndex(char.IsWhiteSpace);
        if (space >= 0 && (stop < 0 || space < stop)) stop = space;
        if (stop >= 0) value = value[..stop];
        return value.Trim().TrimEnd('/');
    }

    public static bool ValidInput(string input)
    {
        var value = input.Trim().Trim('<', '>', '"', '\'');
        bool link = value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        return (!link || value.Contains("/call/join/", StringComparison.OrdinalIgnoreCase)) &&
            Regex.IsMatch(link ? Extract(value) : value, "\\A[A-Za-z0-9_-]{1,512}\\z");
    }

    public static string? Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var items = Regex.Split(input, "[,\\s]+").Where(x => x.Length > 0).ToArray();
        return items.All(ValidInput) ? string.Join(',', items.Select(Extract).Distinct(StringComparer.Ordinal)) : null;
    }
}

public static class ConnectionLink
{
    public const int MaxInputChars = 32 * 1024;

    public static string Build(ConnectionSettings value)
    {
        // Same field names and percent encoding as ClientTransferCodec on Android.
        var fields = new List<KeyValuePair<string, string>>
        {
            new("v", "1"), new("host", value.Host), new("dtls", value.DtlsPort.ToString(CultureInfo.InvariantCulture)),
            new("wg", value.WgPort.ToString(CultureInfo.InvariantCulture)), new("local", value.LocalPort.ToString(CultureInfo.InvariantCulture)),
            new("password", value.Password), new("hashes", value.Hashes)
        };
        string name = NormalizeName(value.Name);
        if (name.Length > 0) fields.Add(new("name", name));
        if (value.MaxWorkers != 0) fields.Add(new("max_workers", value.MaxWorkers.ToString(CultureInfo.InvariantCulture)));
        string result = "wdtt://connect?" + string.Join('&', fields.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        Parse(result, allowMissingHashes: true);
        return result;
    }

    public static string? Extract(string input)
    {
        int start = input.IndexOf("wdtt://", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        string value = input[start..];
        int end = value.IndexOfAny(['\n', '\r', '\t', ' ']);
        if (end >= 0) value = value[..end];
        return value.TrimEnd('.', ',', ';', ')', ']', '}', '»', '"', '\'');
    }

    public static ConnectionSettings Parse(string input, bool allowMissingHashes = false, bool allowOmittedConnection = false)
    {
        if (input.Length > MaxInputChars) throw new FormatException("Link exceeds import limit");
        string clean = Extract(input) ?? input.Trim();
        if (!clean.StartsWith("wdtt://", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        ConnectionSettings result;
        if (clean.StartsWith("wdtt://connect?", StringComparison.OrdinalIgnoreCase))
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var token in clean[(clean.IndexOf('?') + 1)..].Split('&'))
            {
                int equals = token.IndexOf('=');
                if (equals > 0) values[Decode(token[..equals])] = Decode(token[(equals + 1)..]);
            }
            string Get(string key) => values.GetValueOrDefault(key, "");
            if (Get("v") != "1") throw Invalid();
            int max = string.IsNullOrWhiteSpace(Get("max_workers")) ? 0 : Integer(Get("max_workers"));
            if (max != 0 && (max < 9 || max > 108 || max % 9 != 0)) throw Invalid();
            if (!string.IsNullOrWhiteSpace(Get("max_workers")) && max == 0) throw Invalid();
            result = new() { Host = Get("host").Trim(), Password = Get("password").Trim(),
                DtlsPort = Port(Get("dtls")), WgPort = Port(Get("wg")), LocalPort = Port(Get("local")),
                Hashes = Get("hashes"), Name = NormalizeName(Get("name")), MaxWorkers = max };
            if (!(allowOmittedConnection && result.Host.Length == 0 && result.Password.Length == 0)) ValidateConnection(result);
        }
        else
        {
            var items = clean[7..].Split(':');
            if (items.Length != 6) throw Invalid();
            result = new() { Host = items[0].Trim(), DtlsPort = Port(items[1].Trim()), WgPort = Port(items[2].Trim()),
                LocalPort = Port(items[3].Trim()), Password = items[4].Trim(), Hashes = items[5] };
            ValidateConnection(result);
        }
        string[] raw = result.Hashes.Split(',');
        result.Hashes = string.Join(',', raw.Select(VkHashes.Normalize).Where(x => !string.IsNullOrEmpty(x)).Distinct());
        if (result.Hashes.Length == 0 && (!allowMissingHashes || raw.Any(x => !string.IsNullOrWhiteSpace(x)))) throw Invalid();
        return result;
    }

    public static bool ValidHost(string host)
    {
        if (Regex.IsMatch(host, "\\A([0-9]{1,3}\\.){3}[0-9]{1,3}\\z"))
            return host.Split('.').All(x => int.Parse(x, CultureInfo.InvariantCulture) <= 255);
        return host.Length <= 253 && host.Contains('.') && host.Split('.').All(label =>
            label.Length is >= 1 and <= 63 && label[0] != '-' && label[^1] != '-' && label.All(c => char.IsLetterOrDigit(c) || c == '-'));
    }
    public static string NormalizeName(string input)
    {
        string clean = Regex.Replace(new string(input.Select(c => char.IsWhiteSpace(c) ? ' ' : c).Where(c => !char.IsControl(c)).ToArray()), " +", " ").TrimStart();
        return clean[..Math.Min(clean.Length, 48)].TrimEnd();
    }
    private static void ValidateConnection(ConnectionSettings value)
    {
        if (!ValidHost(value.Host) || string.IsNullOrWhiteSpace(value.Password)) throw Invalid();
    }
    private static int Integer(string value) => Regex.IsMatch(value, "\\A[+-]?[0-9]+\\z") && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : throw Invalid();
    private static int Port(string value) { int n = Integer(value); return n is > 0 and <= 65535 ? n : throw Invalid(); }
    private static string Decode(string value)
    {
        if (Regex.IsMatch(value, "%($|[^0-9a-fA-F]|[0-9a-fA-F]($|[^0-9a-fA-F]))")) throw Invalid();
        return WebUtility.UrlDecode(value);
    }
    private static FormatException Invalid() => new("Invalid WDTT v1 connection link");
}

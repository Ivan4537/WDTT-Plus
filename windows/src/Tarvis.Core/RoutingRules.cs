using System.Net;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class RoutingRules
{
    public static string[] ParseInput(string input, bool normalize = true) => input.Split([',', '\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => normalize ? Normalize(value) : value).Distinct(StringComparer.Ordinal).ToArray();

    public static void Validate(RoutingOptions options)
    {
        ValidateApplications(options.Applications);
        if (options.Mode is not ("all" or "include" or "exclude") || options.Rules.Length > 128 || options.Rules.Sum(x => x?.Length ?? 0) > 12000)
            throw new ArgumentException("Invalid routing settings");
        foreach (string rule in options.Rules)
        {
            // Inactive text is a bounded local draft, not a routing instruction.
            // Enabling the list validates its addresses before saving/starting.
            if (rule == null || rule.Length is < 1 or > 253 || rule.Any(char.IsControl)) throw new ArgumentException("Invalid routing rule");
            if (options.Mode != "all") _ = Normalize(rule);
        }
        if (options.Dns.Length > 0)
        {
            string[] addresses = options.Dns.Split(',');
            if (addresses.Length is < 1 or > 4 || addresses.Any(x => !Ipv4(x) || IPAddress.IsLoopback(IPAddress.Parse(x)) || x is "0.0.0.0" or "255.255.255.255")) throw new ArgumentException("Invalid VPN DNS", "dns");
        }
    }
    public static void ValidateApplications(ApplicationRoutingOptions options)
    {
        if (options.Mode is not ("all" or "include" or "exclude") || options.Paths.Length > 32 ||
            options.Mode != "all" && options.Paths.Length == 0 ||
            options.Paths.Sum(path => System.Text.Encoding.UTF8.GetByteCount(path)) > 6000) throw new ArgumentException("Invalid application routing");
        foreach (string path in options.Paths)
        {
            if (System.Text.Encoding.UTF8.GetByteCount(path) is < 7 or > 1024 || !Regex.IsMatch(path, @"\A[A-Za-z]:\\") ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Any(c => char.IsControl(c) || "*?<>|\"".Contains(c)) ||
                path[2..].Contains(':') || path[3..].Split('\\').Any(part => part.Length == 0 || part is "." or ".." || part.TrimEnd('.', ' ') != part))
                throw new ArgumentException("Select an absolute executable path");
        }
    }
    public static RoutingOptions Active(RoutingOptions value)
    {
        Validate(value);
        return new() { Mode = value.Mode, Rules = value.Mode == "all" ? [] : value.Rules.ToArray(), Dns = value.Dns,
            Applications = new() { Mode = value.Applications.Mode, Paths = value.Applications.Mode == "all" ? [] : value.Applications.Paths.ToArray() } };
    }
    public static string Normalize(string value)
    {
        if (value == null || value.Length is < 1 or > 253 || value != value.Trim() || value.Any(char.IsControl)) throw new ArgumentException("Invalid routing rule");
        string[] range = value.Split('-');
        if (range.Length == 2 && Ipv4(range[0]) && Ipv4(range[1]))
        {
            uint first = Number(range[0]), last = Number(range[1]);
            if (first > last) throw new ArgumentException("Invalid IPv4 range");
            return value;
        }
        if (Ipv4(value)) return value;
        string[] subnet = value.Split('/');
        if (subnet.Length == 2 && Ipv4(subnet[0]) && Regex.IsMatch(subnet[1], @"\A(?:[0-9]|[12][0-9]|3[0-2])\z")) return value;
        if (value.Contains(':') || value.Contains('/') || !value.Contains('.') || !Regex.IsMatch(value, @"\A[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\z") ||
            value.Split('.').Any(x => x.Length is < 1 or > 63 || x.StartsWith('-') || x.EndsWith('-')) || value.All(x => char.IsAsciiDigit(x) || x == '.')) throw new ArgumentException("Exact domain required");
        return value.ToLowerInvariant();
    }
    private static bool Ipv4(string value) => value.Split('.').Length == 4 && IPAddress.TryParse(value, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.ToString() == value;
    private static uint Number(string value) => IPAddress.Parse(value).GetAddressBytes().Aggregate(0u, (n, b) => n << 8 | b);
}

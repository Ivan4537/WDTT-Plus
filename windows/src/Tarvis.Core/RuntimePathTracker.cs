using System.Globalization;

namespace Tarvis.Core;

public sealed record RuntimePathSample(long Sequence, long SampledAt, string Kinds, int Active)
{
    public static readonly string[] Names = ["udp", "tcp", "tls", "tls-front", "h2", "h3"];
    public static RuntimePathSample? Parse(string line, int requested)
    {
        if (!line.StartsWith("RUNTIME_PATHS_V1|", StringComparison.Ordinal) || line.Length > 160) return null;
        string[] parts = line.Split('|');
        if (parts.Length != 10 || !Canonical(parts[1], long.MaxValue, out long sequence) || sequence == 0 ||
            !Canonical(parts[2], long.MaxValue, out long at) || at == 0 || requested is < 9 or > 108) return null;
        int total = 0; var kinds = new List<string>();
        for (int i = 0; i < 7; i++)
        {
            if (!Canonical(parts[i + 3], requested, out long count)) return null;
            total += (int)count;
            if (i < Names.Length && count > 0) kinds.Add(Names[i]);
        }
        return total <= requested ? new(sequence, at, string.Join(',', kinds), total) : null;
    }
    private static bool Canonical(string text, long max, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max &&
        value.ToString(CultureInfo.InvariantCulture) == text;
    public static string Describe(string value)
    {
        string[] kinds = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (kinds.Length == 0 || kinds.Distinct().Count() != kinds.Length || kinds.Any(x => !Names.Contains(x))) return "не подтверждён";
        return string.Join(" + ", kinds.Select(x => x switch { "tls-front" => "TLS с SNI", "h2" => "HTTP/2", "h3" => "HTTP/3", _ => x.ToUpperInvariant() })) +
            (kinds.Length > 1 ? " (одновременно)" : "");
    }
}

public sealed class RuntimePathTracker
{
    private RuntimePathSample? current;
    public string Current { get; private set; } = "";
    public void Reset() { current = null; Current = ""; }
    // Only loss of all confirmed channels invalidates an internet probe.
    // Discovery or a different mix of still-working channels is not a restart.
    public bool Apply(RuntimeEvent item, long now)
    {
        string previous = Current;
        switch (item.Kind)
        {
            case "paths" when item.Paths is { } sample:
                if (sample.SampledAt < now - 5 || sample.SampledAt > now + 5 || current != null && sample.Sequence <= current.Sequence) return false;
                current = sample; Current = sample.Kinds; break;
            case "path_ready" when current == null && RuntimePathSample.Names.Contains(item.Value):
                Current = item.Value; break;
            case "path_paused": Current = ""; break;
        }
        return previous.Length > 0 && Current.Length == 0;
    }
}

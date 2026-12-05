using System.Globalization;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class SharingDiagnostics
{
    private const string Stages = "защита DNS|источник раздачи Windows|сеть устройств|проверка адресов|защита маршрутов";
    public static string? Detail(IEnumerable<LogEntry> logs)
    {
        // Reports exclude arbitrary log text, NIC names and addresses. Export
        // only our fixed stage vocabulary and numeric Windows failure code.
        foreach (var entry in logs.Where(value => value.Code.StartsWith("sharing_", StringComparison.Ordinal)).Reverse())
        {
            var match = Regex.Match(entry.Message, @"(?:^| )Этап: (" + Stages + @"); код Windows: 0x([0-9A-F]{8})\.\z", RegexOptions.CultureInvariant);
            if (match.Success && uint.TryParse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return match.Value.TrimStart();
        }
        return null;
    }
}

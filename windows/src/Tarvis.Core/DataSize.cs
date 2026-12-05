using System.Globalization;

namespace Tarvis.Core;

public static class DataSize
{
    private static readonly string[] Units = ["Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ", "ЭБ"];

    // Match the 1024-byte units used by the Android client and Windows.
    // Only presentation is rounded; stored and transferred counters stay exact.
    public static string Format(long bytes, IFormatProvider? formatProvider = null)
    {
        if (bytes < 0) return "—";
        decimal value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        value = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        return value.ToString("0.##", formatProvider ?? CultureInfo.CurrentCulture) + " " + Units[unit];
    }
}

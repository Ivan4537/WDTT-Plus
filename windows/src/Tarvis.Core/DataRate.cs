using System.Globalization;

namespace Tarvis.Core;

public static class DataRate
{
    private static readonly string[] Units = ["бит/с", "Кбит/с", "Мбит/с", "Гбит/с", "Тбит/с", "Пбит/с", "Эбит/с"];

    // Network rates use decimal prefixes; byte totals use DataSize's 1024 scale.
    public static string Format(decimal bitsPerSecond, IFormatProvider? provider = null)
    {
        if (bitsPerSecond < 0) return "—";
        decimal value = bitsPerSecond;
        int unit = 0;
        while (value >= 1000 && unit < Units.Length - 1) { value /= 1000; unit++; }
        value = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (value >= 1000 && unit < Units.Length - 1) { value /= 1000; unit++; }
        return value.ToString("0.##", provider ?? CultureInfo.CurrentCulture) + " " + Units[unit];
    }
}

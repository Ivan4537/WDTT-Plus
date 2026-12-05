namespace Tarvis.Core;

// Logical XAML pixels: never impose a desktop minimum larger than the owner.
public readonly record struct BrowserViewport(double Width, double Height)
{
    public static BrowserViewport Fit(double width, double height, double preferredWidth, double chromeHeight = 184)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || !double.IsFinite(preferredWidth) || !double.IsFinite(chromeHeight) || width <= 0 || height <= 0 || chromeHeight < 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        return new(Math.Min(Math.Max(1, width - 80), Math.Clamp(preferredWidth, 720, 1040)), Math.Max(1, height - Math.Max(184, chromeHeight)));
    }
}

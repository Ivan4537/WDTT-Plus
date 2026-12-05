namespace Tarvis.App;

// UI preferences use logical units and a position within the monitor's work
// area, rather than pixels tied to a particular screen or its taskbar position.
internal sealed record WindowLayoutPreference(double Width, double Height, double Left, double Top, string Monitor, bool Maximized)
{
    internal bool Valid => double.IsFinite(Width) && Width is >= 100 and <= 32768 &&
        double.IsFinite(Height) && Height is >= 100 and <= 32768 &&
        double.IsFinite(Left) && Left is >= 0 and <= 1 &&
        double.IsFinite(Top) && Top is >= 0 and <= 1 && Monitor is { Length: > 0 and <= 128 };
}

internal readonly record struct WindowBounds(int X, int Y, int Width, int Height);

internal static class WindowLayout
{
    internal const double MinimumWidth = 760, MinimumHeight = 580;

    internal static WindowBounds Restore(WindowLayoutPreference? saved, WindowBounds work, double scale, double preferredWidth)
    {
        if (!double.IsFinite(scale) || scale <= 0 || work.Width <= 0 || work.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (saved?.Valid != true) saved = null;
        // The initial width includes the navigation threshold and its margins.
        // Rounding down half a physical pixel can collapse the navigation again.
        double requestedWidth = saved == null ? Math.Ceiling(preferredWidth * scale) : saved.Width * scale;
        int width = Fit(requestedWidth, MinimumWidth * scale, work.Width);
        int height = Fit(saved == null ? work.Height * .85 : saved.Height * scale, MinimumHeight * scale, work.Height);
        return new(work.X + (int)Math.Round((work.Width - width) * (saved?.Left ?? .5)),
            work.Y + (int)Math.Round((work.Height - height) * (saved?.Top ?? .5)), width, height);
    }

    internal static WindowLayoutPreference Capture(WindowBounds bounds, WindowBounds work, double scale, string monitor)
        => new(bounds.Width / scale, bounds.Height / scale,
            Fraction(bounds.X - work.X, work.Width - bounds.Width),
            Fraction(bounds.Y - work.Y, work.Height - bounds.Height), monitor, false);

    private static double Fraction(int offset, int available) => available <= 0 ? .5 : Math.Clamp((double)offset / available, 0, 1);
    private static int Fit(double size, double minimum, int available)
        => (int)Math.Round(Math.Clamp(size, Math.Min(minimum, available), available));
}

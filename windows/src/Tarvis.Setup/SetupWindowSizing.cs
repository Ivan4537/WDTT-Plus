using System.Drawing;

namespace Tarvis.Setup;

internal static class SetupWindowSizing
{
    internal const double TransitionMilliseconds = 200;

    internal static Rectangle Fit(Rectangle current, Rectangle work, int preferredHeight, Size minimum)
    {
        if (work.Width <= 0 || work.Height <= 0) throw new ArgumentOutOfRangeException(nameof(work));
        int width = Math.Clamp(current.Width, Math.Min(minimum.Width, work.Width), work.Width);
        int height = Math.Clamp(preferredHeight, Math.Min(minimum.Height, work.Height), work.Height);
        return new(Math.Clamp(current.Left, work.Left, work.Right - width),
            Math.Clamp(current.Top, work.Top, work.Bottom - height), width, height);
    }

    internal static Rectangle Frame(Rectangle from, Rectangle to, double elapsedMilliseconds)
    {
        double t = Math.Clamp(elapsedMilliseconds / TransitionMilliseconds, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        int Mix(int a, int b) => (int)Math.Round(a + ((double)b - a) * eased);
        return new(Mix(from.X, to.X), Mix(from.Y, to.Y), Mix(from.Width, to.Width), Mix(from.Height, to.Height));
    }
}

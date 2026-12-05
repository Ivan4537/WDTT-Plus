using System.ComponentModel;
using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Tarvis.Setup;

internal sealed record SetupColors(Color Background, Color Surface, Color Text, Color Muted, Color Border,
    Color Accent, Color OnAccent, Color AccentHover, Color AccentPressed, Color Hover, Color Success, Color Warning, Color Error)
{
    internal static SetupColors Read()
    {
        if (SystemInformation.HighContrast)
            return new(SystemColors.Control, SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
                SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Highlight, SystemColors.Highlight, SystemColors.Control,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText);
        bool dark = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            dark = key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        return dark ? new(Color.FromArgb(25, 28, 33), Color.FromArgb(34, 38, 44), Color.FromArgb(242, 244, 248), Color.FromArgb(184, 194, 205), Color.FromArgb(68, 77, 88),
            Color.FromArgb(89, 174, 243), Color.FromArgb(12, 29, 42), Color.FromArgb(123, 191, 246), Color.FromArgb(64, 153, 223), Color.FromArgb(45, 52, 61), Color.FromArgb(113, 208, 149), Color.FromArgb(239, 190, 99), Color.FromArgb(255, 147, 147)) :
            new(Color.FromArgb(246, 248, 251), Color.White, Color.FromArgb(31, 39, 49), Color.FromArgb(83, 96, 111), Color.FromArgb(213, 221, 231),
                Color.FromArgb(0, 103, 181), Color.White, Color.FromArgb(0, 88, 157), Color.FromArgb(0, 73, 132), Color.FromArgb(236, 243, 250), Color.FromArgb(29, 126, 68), Color.FromArgb(145, 95, 16), Color.FromArgb(177, 45, 50));
    }
}

internal sealed class SetupPanel : Panel
{
    internal SetupPanel() { DoubleBuffered = true; }
}

internal sealed class SetupTable : TableLayoutPanel
{
    internal SetupTable() { DoubleBuffered = true; }
}

internal sealed class SetupFlow : FlowLayoutPanel
{
    internal SetupFlow() { DoubleBuffered = true; }
}

// Keep Label's cached native sizing. Remove font-dependent GDI padding only
// when drawing so headings and body text share the same left alignment.
internal sealed class SetupLabel : Label
{
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;

    protected override void OnPaint(PaintEventArgs e)
    {
        var bounds = new Rectangle(Padding.Left, Padding.Top,
            Math.Max(0, ClientSize.Width - Padding.Horizontal), Math.Max(0, ClientSize.Height - Padding.Vertical));
        TextRenderer.DrawText(e.Graphics, Text, Font, bounds,
            Enabled ? ForeColor : SystemColors.GrayText, TextFlags | TextFormatFlags.PreserveGraphicsClipping);
    }
}

internal sealed class SetupCard : Panel
{
    private readonly SetupColors colors;
    internal SetupCard(SetupColors colors) { this.colors = colors; EdgeColor = colors.Border; DoubleBuffered = true; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color EdgeColor { get; set; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(1, 1, Width - 3, Height - 3);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        float radius = Math.Min(10 * DeviceDpi / 96f, Math.Min(bounds.Width, bounds.Height) / 2);
        using var path = new GraphicsPath(); float diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90); path.CloseFigure();
        using var fill = new SolidBrush(colors.Surface); e.Graphics.FillPath(fill, path);
        using var edge = new Pen(EdgeColor, DeviceDpi / 96f); e.Graphics.DrawPath(edge, path);
    }
    protected override void OnControlAdded(ControlEventArgs e)
    { base.OnControlAdded(e); if (e.Control != null) PaintChildren(e.Control); }
    private void PaintChildren(Control control)
    { control.BackColor = colors.Surface; foreach (Control child in control.Controls) PaintChildren(child); }
}

internal sealed class SetupSymbol : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string Symbol { get; set; } = "info";
    internal SetupSymbol() { SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true); BackColor = Color.Transparent; TabStop = false; }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Draw(e.Graphics, Symbol, ForeColor, ClientRectangle); }
    internal static Bitmap ImageFor(string symbol, Color color, int size)
    {
        var image = new Bitmap(size + 8, size);
        using var graphics = Graphics.FromImage(image); Draw(graphics, symbol, color, new Rectangle(0, 0, size, size)); return image;
    }
    private static void Draw(Graphics graphics, string symbol, Color color, Rectangle bounds)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var state = graphics.Save(); float side = Math.Min(bounds.Width, bounds.Height);
        graphics.TranslateTransform(bounds.Left + (bounds.Width - side) / 2f, bounds.Top + (bounds.Height - side) / 2f);
        graphics.ScaleTransform(side / 24, side / 24);
        using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (symbol is "check" or "info")
        {
            graphics.DrawEllipse(pen, 2, 2, 20, 20);
            if (symbol == "check") graphics.DrawLines(pen, (PointF[])[new PointF(7, 12), new PointF(10.5f, 15.5f), new PointF(17, 8.5f)]);
            else { graphics.DrawLine(pen, 12, 11, 12, 17); graphics.DrawLine(pen, 12, 7, 12, 7.2f); }
        }
        else if (symbol == "open")
        { graphics.DrawLines(pen, (PointF[])[new(10, 4), new(4, 4), new(4, 20), new(20, 20), new(20, 14)]); graphics.DrawLines(pen, (PointF[])[new(14, 3), new(21, 3), new(21, 10)]); graphics.DrawLine(pen, 12, 12, 21, 3); }
        else if (symbol == "remove")
        { graphics.DrawLine(pen, 4, 6, 20, 6); graphics.DrawLines(pen, (PointF[])[new(6, 6), new(7, 21), new(17, 21), new(18, 6)]); graphics.DrawLines(pen, (PointF[])[new(9, 5), new(9, 2), new(15, 2), new(15, 5)]); graphics.DrawLine(pen, 10, 10, 10, 17); graphics.DrawLine(pen, 14, 10, 14, 17); }
        else if (symbol == "update")
        { graphics.DrawArc(pen, 3, 3, 18, 18, 35, 285); graphics.DrawLines(pen, (PointF[])[new(14, 3), new(20, 3), new(20, 9)]); }
        else if (symbol == "repair")
        { graphics.DrawLines(pen, (PointF[])[new(13, 5), new(13, 9), new(17, 11), new(21, 8)]); graphics.DrawArc(pen, 11, 2, 11, 11, 335, 240); graphics.DrawLines(pen, (PointF[])[new(12, 11), new(3, 19), new(5, 22), new(15, 13)]); }
        else
        { graphics.DrawLines(pen, (PointF[])[new(3, 7), new(12, 2), new(21, 7), new(21, 17), new(12, 22), new(3, 17), new(3, 7), new(12, 12), new(21, 7)]); graphics.DrawLine(pen, 12, 12, 12, 22); }
        graphics.Restore(state);
    }
}

using System.Drawing;
using Tarvis.Setup;

namespace Tarvis.Core.Tests;

public sealed class SetupWindowSizingTests
{
    [Theory]
    [InlineData(1)] [InlineData(1.25)] [InlineData(2)]
    public void Compact_page_keeps_width_and_header_position(double scale)
    {
        int Px(int value) => (int)Math.Round(value * scale);
        var current = new Rectangle(Px(100), Px(60), Px(760), Px(700));
        var compact = SetupWindowSizing.Fit(current, new(0, 0, Px(1440), Px(900)), Px(350), new(Px(620), Px(260)));
        Assert.Equal(current.Left, compact.Left); Assert.Equal(current.Top, compact.Top);
        Assert.Equal(current.Width, compact.Width); Assert.Equal(Px(350), compact.Height);
    }

    [Fact]
    public void Expansion_near_taskbar_fits_the_work_area()
    {
        var work = new Rectangle(-1920, 40, 1920, 1000);
        var bounds = SetupWindowSizing.Fit(new(-1500, 600, 950, 400), work, 900, new(775, 350));
        Assert.True(work.Contains(bounds)); Assert.Equal(140, bounds.Top); Assert.Equal(900, bounds.Height);
    }

    [Fact]
    public void Oversized_content_and_minimum_still_fit_a_small_work_area()
    {
        var work = new Rectangle(500, -500, 600, 300);
        Assert.Equal(work, SetupWindowSizing.Fit(new(0, 0, 950, 900), work, 3000, new(775, 400)));
    }

    [Theory]
    [InlineData(800, 350)] [InlineData(350, 800)]
    public void Variable_frame_timing_never_overshoots_and_finishes_exactly(int start, int end)
    {
        var from = new Rectangle(40, 50, 760, start); var to = new Rectangle(40, 50, 760, end);
        Assert.Equal(from, SetupWindowSizing.Frame(from, to, -1));
        int previous = start;
        foreach (double elapsed in new double[] { 0, 3, 19, 42, 93, 148, 199, 200, 300 })
        {
            var frame = SetupWindowSizing.Frame(from, to, elapsed);
            Assert.Equal(from.Width, frame.Width); Assert.Equal(from.Location, frame.Location);
            Assert.InRange(frame.Height, Math.Min(start, end), Math.Max(start, end));
            Assert.True(end > start ? frame.Height >= previous : frame.Height <= previous);
            previous = frame.Height;
        }
        Assert.Equal(to, SetupWindowSizing.Frame(from, to, 500));
    }
}

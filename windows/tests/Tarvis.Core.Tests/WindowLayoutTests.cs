using Tarvis.App;

namespace Tarvis.Core.Tests;

public sealed class WindowLayoutTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void FirstLaunchUsesLogicalNavigationWidth(double scale)
    {
        var work = new WindowBounds(0, 0, 1920, 1040);
        var bounds = WindowLayout.Restore(null, work, scale, 1106);
        Assert.True(bounds.Width / scale > 1050);
        Assert.True(bounds.Width >= Math.Ceiling(1106 * scale));
        Assert.True(bounds.Height <= work.Height);
        Assert.Equal((int)Math.Round((work.Width - bounds.Width) / 2.0), bounds.X);
    }

    [Fact]
    public void UserSizeAndPositionSurviveDpiAndTaskbarChanges()
    {
        var originalWork = new WindowBounds(-1920, 48, 1920, 1032);
        var original = new WindowBounds(-1800, 100, 1200, 800);
        var saved = WindowLayout.Capture(original, originalWork, 1, "monitor");
        Assert.Equal(original, WindowLayout.Restore(saved, originalWork, 1, 1106));
        var newWork = new WindowBounds(0, 0, 2560, 1400);
        var result = WindowLayout.Restore(saved, newWork, 1.25, 1106);
        Assert.Equal(1500, result.Width);
        Assert.Equal(1000, result.Height);
        Assert.InRange(result.X, 0, newWork.Width - result.Width);
        Assert.InRange(result.Y, 0, newWork.Height - result.Height);
    }

    [Fact]
    public void SmallerUserChoiceIsNotReplacedWithFirstLaunchWidth()
    {
        var saved = new WindowLayoutPreference(800, 600, 0, 1, "monitor", false);
        Assert.Equal(new(0, 440, 800, 600), WindowLayout.Restore(saved, new(0, 0, 1920, 1040), 1, 1106));
    }

    [Fact]
    public void DisconnectedMonitorOrSmallerDesktopCannotLeaveWindowOffscreen()
    {
        var saved = new WindowLayoutPreference(1600, 1000, 1, 1, "gone", true);
        var work = new WindowBounds(40, 30, 800, 500);
        Assert.Equal(work, WindowLayout.Restore(saved, work, 1.5, 1106));
    }

    [Theory]
    [InlineData(double.NaN, 800, .5)]
    [InlineData(double.PositiveInfinity, 800, .5)]
    [InlineData(1200, -800, .5)]
    [InlineData(1200, 800, -1)]
    [InlineData(1200, 800, 2)]
    public void DamagedPreferenceFallsBackToDefault(double width, double height, double position)
    {
        var work = new WindowBounds(0, 0, 1920, 1040);
        var saved = new WindowLayoutPreference(width, height, position, .5, "monitor", false);
        Assert.Equal(WindowLayout.Restore(null, work, 1, 1106), WindowLayout.Restore(saved, work, 1, 1106));
    }
}

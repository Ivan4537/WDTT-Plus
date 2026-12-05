using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HoldConfirmationTests
{
    [Fact] public void RequiresThreeContinuousSecondsAndConfirmsOnlyOnce()
    {
        var hold = new HoldConfirmation();
        Assert.False(hold.Update(true, true, 100));
        Assert.False(hold.Update(true, true, 3099));
        Assert.Equal(1, hold.SecondsRemaining);
        Assert.True(hold.Update(true, true, 3100));
        Assert.Equal(1, hold.Progress); Assert.Equal(0, hold.SecondsRemaining);
        Assert.False(hold.Update(true, true, 9000));
    }
    [Theory] [InlineData(false, true)] [InlineData(true, false)]
    public void ReleaseOrUnavailableControlRestartsTheFullCountdown(bool pressed, bool ready)
    {
        var hold = new HoldConfirmation();
        hold.Update(true, true, 100); hold.Update(true, true, 2000);
        Assert.False(hold.Update(pressed, ready, 3000));
        Assert.Equal(0, hold.Progress);
        Assert.False(hold.Update(true, true, 4000));
        Assert.False(hold.Update(true, true, 6999));
        Assert.True(hold.Update(true, true, 7000));
    }
    [Fact] public void ExplicitFocusResetAndBackwardsTimeCannotConfirm()
    {
        var hold = new HoldConfirmation();
        hold.Update(true, true, 5000);
        Assert.False(hold.Update(true, true, 100)); Assert.Equal(0, hold.Progress);
        hold.Reset(); Assert.Equal(3, hold.SecondsRemaining);
        Assert.False(hold.Update(true, true, 9000));
        Assert.False(hold.Update(true, true, 11999));
    }
}

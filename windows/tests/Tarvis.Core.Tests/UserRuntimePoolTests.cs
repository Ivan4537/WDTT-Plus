namespace Tarvis.Core.Tests;

public sealed class UserRuntimePoolTests
{
    private sealed class Runtime { public bool Active; public string Secret = ""; }
    private static UserRuntimePool<Runtime> Pool() => new(() => new(), value => value.Active);
    [Fact] public void AccountsHaveIndependentRuntimeAndSecrets()
    {
        var pool = Pool(); pool.ForUser("one").Secret = "private";
        Assert.NotSame(pool.ForUser("one"), pool.ForUser("two"));
        Assert.Empty(pool.ForUser("two").Secret);
    }
    [Fact] public void FirstStartReservesTheMachineBeforeItBecomesActive()
    {
        var pool = Pool();
        using (pool.Enter("one", "connect"))
        {
            Assert.True(pool.OtherUserBusy("two"));
            Assert.Throws<OtherWindowsUserActiveException>(() => pool.Enter("two", "connect"));
            using var status = pool.Enter("two", "status");
            using var exit = pool.Enter("two", "disconnect");
        }
        using var next = pool.Enter("two", "connect");
    }
    [Fact] public void AnActiveOwnerBlocksTheOtherStartButNotItsExit()
    {
        var pool = Pool(); pool.ForUser("one").Active = true;
        using var exit = pool.Enter("two", "disconnect");
        Assert.Throws<OtherWindowsUserActiveException>(() => pool.Enter("two", "check_hashes"));
        Assert.True(pool.ForUser("one").Active);
        using var own = pool.Enter("one", "connect_if_current");
    }
    [Fact] public void FailedAndRepeatedReleaseDoesNotLeaveAReservation()
    {
        var pool = Pool(); var first = pool.Enter("one", "connect");
        first.Dispose(); first.Dispose();
        using var next = pool.Enter("two", "connect");
        Assert.True(pool.OtherUserBusy("one"));
    }
    [Fact] public void ALastSessionLogoffTargetsOnlyItsAccount()
    {
        var pool = Pool(); pool.RegisterSession("one", 1); pool.RegisterSession("one", 3); pool.RegisterSession("two", 2);
        Assert.Empty(pool.EndSession(1));
        Assert.Equal(new[] { "one" }, pool.EndSession(3));
        Assert.Empty(pool.EndSession(3));
        Assert.Equal(new[] { "two" }, pool.EndSession(2));
    }
    [Fact] public void ANewSessionCancelsThePendingLogoffDecision()
    {
        var pool = Pool(); pool.RegisterSession("one", 1);
        Assert.Equal(new[] { "one" }, pool.EndSession(1));
        Assert.False(pool.HasSessions("one"));
        pool.RegisterSession("one", 4);
        Assert.True(pool.HasSessions("one"));
        Assert.False(pool.HasSessions("two"));
    }
}

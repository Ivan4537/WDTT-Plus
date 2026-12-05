using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class SharingRestorationTests
{
    [Fact]
    public async Task WindowsAlreadyRestoredTheOriginalNetworkDespiteADifferentAppliedJournal()
    {
        bool released = false;
        await SharingRestoration.RunAsync(() => true, () => false,
            () => throw new InvalidOperationException("No ICS writes needed"),
            () => throw new InvalidOperationException("Do not overwrite the original settings"),
            () => { released = true; return Task.CompletedTask; });
        Assert.True(released);
    }

    [Fact]
    public async Task PausingCanItselfRestoreTheOriginalConfiguration()
    {
        bool original = false, released = false;
        await SharingRestoration.RunAsync(() => original, () => true,
            () => { original = true; return Task.CompletedTask; },
            () => throw new InvalidOperationException("Already restored by Windows"),
            () => { released = true; return Task.CompletedTask; });
        Assert.True(released);
    }

    [Fact]
    public async Task OwnedConfigurationIsRestoredBeforeProtectionIsRemoved()
    {
        bool original = false, paused = false, released = false;
        await SharingRestoration.RunAsync(() => original, () => true,
            () => { paused = true; return Task.CompletedTask; },
            () => { Assert.True(paused); Assert.False(released); original = true; return Task.CompletedTask; },
            () => { Assert.True(original); released = true; return Task.CompletedTask; });
        Assert.True(released);
    }

    [Fact]
    public async Task ForeignChangesKeepProtectionAndAreNeverOverwritten()
    {
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingRestoration.RunAsync(() => false, () => false,
            () => throw new InvalidOperationException("Do not pause foreign ICS roles"),
            () => throw new InvalidOperationException("Foreign settings must survive"),
            () => throw new InvalidOperationException("Protection must remain")));
        Assert.Equal("sharing_restore_conflict", error.Code);
    }

    [Fact]
    public async Task OwnershipLostDuringPauseMustNotAuthorizeFurtherNetworkWrites()
    {
        bool owned = true;
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingRestoration.RunAsync(() => false, () => owned,
            () => { owned = false; return Task.CompletedTask; },
            () => throw new InvalidOperationException("Foreign state appeared during pause"),
            () => throw new InvalidOperationException("Protection must remain")));
        Assert.Equal("sharing_restore_conflict", error.Code);
    }

    [Fact]
    public async Task ConcurrentExternalEditAfterTheInitialCheckPreventsRelease()
    {
        int reads = 0;
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingRestoration.RunAsync(() => ++reads == 1, () => true,
            () => Task.CompletedTask, () => Task.CompletedTask,
            () => throw new InvalidOperationException("The network changed before release")));
        Assert.Equal("sharing_restore_conflict", error.Code);
    }

    [Fact]
    public async Task PartialRestorationMustNotRemoveProtection()
    {
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingRestoration.RunAsync(() => false, () => true,
            () => Task.CompletedTask, () => Task.CompletedTask,
            () => throw new InvalidOperationException("Incomplete restore")));
        Assert.Equal("sharing_restore_conflict", error.Code);
    }

    [Fact]
    public async Task AWindowsFailureCannotFallThroughToReleasingProtection()
    {
        var failure = new IOException("Simulated rejected ICS call");
        var error = await Assert.ThrowsAsync<IOException>(() => SharingRestoration.RunAsync(() => false, () => true,
            () => Task.CompletedTask, () => throw failure,
            () => throw new InvalidOperationException("Failed restore must keep protection")));
        Assert.Same(failure, error);
    }
}

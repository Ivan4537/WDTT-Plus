using Tarvis.Core;

namespace Tarvis.Platform;

public static class SharingRestoration
{
    // A failed ICS operation or Windows itself may already have restored the
    // original configuration. That needs no network writes, even if the last
    // applied state in our journal differs. Never adopt another configuration.
    public static async Task RunAsync(Func<bool> isOriginal, Func<bool> ownsCurrent,
        Func<Task> pause, Func<Task> restore, Func<Task> releaseProtection)
    {
        if (!isOriginal())
        {
            if (!ownsCurrent()) throw new VpnSharingException("sharing_restore_conflict");
            await pause().ConfigureAwait(false);
            if (!isOriginal())
            {
                if (!ownsCurrent()) throw new VpnSharingException("sharing_restore_conflict");
                await restore().ConfigureAwait(false);
            }
        }
        // Verify the complete original configuration again before releasing
        // protection. A partial restore or concurrent external edit must fail.
        if (!isOriginal()) throw new VpnSharingException("sharing_restore_conflict");
        await releaseProtection().ConfigureAwait(false);
    }
}

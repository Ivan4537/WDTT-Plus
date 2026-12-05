namespace Tarvis.Core;

// Optional convenience setting, independent of the forwarding/traffic guard.
// Persist the restoration intent before changing Windows, including when a
// system call times out after applying its change.
public sealed class HotspotTimeoutLease(Func<bool> read, Action<bool> write, Action<bool> save)
{
    public bool Pending { get; private set; }
    public string State { get; private set; } = "";
    public void Load(bool pending) { Pending = pending; }
    public void Begin()
    {
        if (Pending) { Restore(); if (Pending) return; }
        try
        {
            if (!read()) { State = "already_off"; return; }
            save(true); Pending = true;
            write(false);
            if (read()) throw new IOException("Hotspot timeout change not confirmed");
            State = "disabled";
        }
        catch (Exception error) when (Expected(error))
        {
            if (Pending) Restore();
            if (!Pending) State = "unavailable";
        }
    }
    public void Observe()
    {
        if (!Pending || State != "disabled") return;
        try
        {
            if (!read()) return;
            // The user/Windows has enabled it again. Do not fight that change.
            save(false); Pending = false; State = "changed";
        }
        catch (Exception error) when (Expected(error)) { State = "unconfirmed"; }
    }
    public void Restore()
    {
        if (!Pending) return;
        try
        {
            if (!read()) write(true);
            if (!read()) throw new IOException("Hotspot timeout restoration not confirmed");
            save(false); Pending = false; State = "restored";
        }
        catch (Exception error) when (Expected(error)) { State = "restore_failed"; }
    }
    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException;
}

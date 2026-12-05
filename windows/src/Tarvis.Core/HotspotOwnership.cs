namespace Tarvis.Core;

// Deliberately session-local. A running access point after an application
// restart is Windows/user-owned, even when its configuration looks familiar.
public sealed class HotspotOwnership
{
    private int? slot;
    private string identity = "";
    public bool Owned => slot != null;
    public bool StopRequested { get; private set; }
    public void Started(int profileSlot, string configurationIdentity)
    {
        if (configurationIdentity.Length == 0) throw new ArgumentException("Missing hotspot identity");
        slot = profileSlot; identity = configurationIdentity; StopRequested = false;
    }
    public void Observe(string state, string configurationIdentity)
    {
        if (state != "On" || configurationIdentity != identity) Clear();
    }
    public bool RequestStop(int profileSlot)
    {
        if (slot != profileSlot) return false;
        StopRequested = true; return true;
    }
    public void KeepRunning(int profileSlot) { if (slot == profileSlot) StopRequested = false; }
    public void Clear() { slot = null; identity = ""; StopRequested = false; }
}

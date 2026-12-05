using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Platform;

// Machine-wide setting: the service owns one restoration journal, independently
// of the user-specific profile and the critical ICS lease. Failure here must
// never retain forwarding filters or prevent an ordinary VPN connection.
internal static class HotspotPowerLease
{
    private static readonly object gate = new();
    private static readonly HotspotTimeoutLease policy = new(() => InternetSharing.HotspotTimeout(),
        enabled => { _ = InternetSharing.HotspotTimeout(enabled); }, Save);
    private static readonly HotspotPowerOwners owners = new(policy, () => Environment.TickCount64);
    private static bool recovered;
    private static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tarvis-VpnSharing", "hotspot-power.json");
    private static string storageError = "";
    private static long observedAt;
    public static string State { get { lock (gate) return storageError.Length > 0 ? storageError : policy.State; } }
    private static void CheckFile()
    {
        VpnSharingLease.ProtectDirectory();
        var file = new FileInfo(PathName);
        if (!file.Exists) return;
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length is < 1 or > 1024) throw new IOException("Invalid hotspot power journal");
        var owner = file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner == null || !(owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
            throw new IOException("Untrusted hotspot power journal");
    }
    private static void Save(bool pending)
    {
        CheckFile();
        if (!pending) { File.Delete(PathName); return; }
        string temporary = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { file.Write("{\"format\":1,\"restoreTimeout\":true}"u8); file.Flush(true); }
            File.Move(temporary, PathName, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static void Recover()
    {
        lock (gate)
        {
            if (recovered) return;
            recovered = true;
            try
            {
                if (!File.Exists(PathName)) return;
                CheckFile();
                using var doc = JsonDocument.Parse(File.ReadAllBytes(PathName));
                if (doc.RootElement.GetProperty("format").GetInt32() != 1 || !doc.RootElement.GetProperty("restoreTimeout").GetBoolean())
                    throw new IOException("Invalid hotspot power journal");
                policy.Load(true); policy.Restore();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or System.Security.SecurityException)
            { storageError = "restore_failed"; }
        }
    }
    public static void Begin(Guid owner, TimeSpan? lifetime = null) { lock (gate) { if (storageError.Length == 0) owners.Acquire(owner, lifetime); } }
    public static void Restore(Guid owner) { lock (gate) owners.Release(owner); }
    public static void Observe()
    {
        lock (gate)
        {
            owners.Expire();
            if (Environment.TickCount64 - observedAt < 10000) return;
            observedAt = Environment.TickCount64; policy.Observe();
        }
    }
}

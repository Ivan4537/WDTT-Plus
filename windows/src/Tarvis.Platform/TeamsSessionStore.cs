using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Platform;

// Only the SYSTEM service opens this store. The authenticated pipe SID is part
// of its scope; clients cannot choose a path, encryption key or another user.
public static class TeamsSessionStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Tarvis.Teams.Session.v1");
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tarvis-Teams");
    private static string Scope(string user, TeamsSessionScope scope)
    {
        if (!new SecurityIdentifier(user).IsAccountSid() || scope.Slot is < 0 or > 2 ||
            !Guid.TryParseExact(scope.DeviceId, "D", out var device) || device == Guid.Empty ||
            !Guid.TryParseExact(scope.ProfileId, "D", out var profile) || profile == Guid.Empty) throw new ArgumentException("Guest scope invalid");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{user}|{scope.DeviceId}|{scope.Slot}|{scope.ProfileId}"))).ToLowerInvariant();
    }
    public static void Remove(string user, TeamsSessionScope scope)
    {
        string name = Scope(user, scope);
        if (!Directory.Exists(Root)) return;
        ProtectRoot();
        foreach (string suffix in new[] { ".state", ".state.lock", ".key" })
        {
            string path = Path.Combine(Root, name + suffix); RejectLink(path);
            if (File.Exists(path)) File.Delete(path);
        }
    }
    public static TeamsStartup Open(string user, StartRequest start, bool retryPending)
    {
        if (!new SecurityIdentifier(user).IsAccountSid()) throw new UnauthorizedAccessException();
        StartValidation.Validate(start);
        if (!start.VkTeams) throw new ArgumentException("Guest mode required");
        ProtectRoot();
        string scope = Scope(user, new(start.DeviceId, start.Slot, start.TeamsProfileId));
        string path = Path.Combine(Root, scope), keyPath = path + ".key";
        RejectLink(keyPath); RejectLink(path + ".state"); RejectLink(path + ".state.lock");
        byte[] key;
        if (File.Exists(keyPath))
        {
            if (new FileInfo(keyPath).Length is < 1 or > 4096) throw new IOException("Guest key invalid");
            key = ProtectedData.Unprotect(File.ReadAllBytes(keyPath), Entropy, DataProtectionScope.LocalMachine);
        }
        else
        {
            // Never replace a missing key beside an existing encrypted session.
            if (File.Exists(path + ".state")) throw new IOException("Guest key missing");
            key = RandomNumberGenerator.GetBytes(32);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { file.Write(ProtectedData.Protect(key, Entropy, DataProtectionScope.LocalMachine)); file.Flush(true); }
                File.Move(temp, keyPath);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        try
        {
            if (key.Length != 32) throw new IOException("Guest key invalid");
            return new(path + ".state", Convert.ToBase64String(key).TrimEnd('=').Replace('+', '-').Replace('/', '_'), retryPending);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static void RejectLink(string path)
    { if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Guest store redirection"); }
    private static bool Trusted(IdentityReference? value) => value is SecurityIdentifier sid &&
        (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    private static void ProtectRoot()
    {
        for (var p = new DirectoryInfo(Root); p != null; p = p.Parent)
            if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Guest store redirection");
        var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var directory = new DirectoryInfo(Root);
        if (directory.Exists)
        {
            var current = directory.GetAccessControl();
            if (!Trusted(current.GetOwner(typeof(SecurityIdentifier)))) throw new IOException("Guest store owner invalid");
            foreach (FileSystemAccessRule rule in current.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !Trusted(rule.IdentityReference) &&
                    (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0)
                    throw new IOException("Guest store permissions invalid");
            directory.SetAccessControl(security);
        }
        else directory.Create(security);
    }
}

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Tarvis.Platform;

[SupportedOSPlatform("windows")]
internal static class IcsComLog
{
    private static readonly object Gate = new();
    private const long Limit = 8 * 1024 * 1024;
    internal static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tarvis-VpnSharing", "ics-com.log");
    internal static void Append(string line)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem) throw new UnauthorizedAccessException("ICS log is written by the service only");
        lock (Gate)
        {
            // The COM helper, service and context collector share this file.
            // Retry only sharing violations; never wait indefinitely on logging.
            for (int attempt = 0; ; attempt++)
            {
                try { AppendLocked(line); return; }
                catch (IOException error) when (attempt < 20 && (error.HResult & 0xffff) is 32 or 33)
                { Thread.Sleep(5); }
            }
        }
    }
    private static void AppendLocked(string line)
    {
            string path = PathName, directory = Path.GetDirectoryName(path)!;
            Protect(directory);
            CheckFile(path); CheckFile(path + ".previous");
            if (File.Exists(path) && new FileInfo(path).Length >= Limit) File.Move(path, path + ".previous", true);
            // Closing each record flushes it to Windows before the COM call;
            // forcing a physical disk sync per property would distort timings.
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine(line);
    }
    private static bool Trusted(IdentityReference? owner) => owner is SecurityIdentifier sid &&
        (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    private static void Protect(string path)
    {
        for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("ICS log redirection");
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            var security = directory.GetAccessControl();
            if (!Trusted(security.GetOwner(typeof(SecurityIdentifier)))) throw new IOException("Untrusted ICS log directory");
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !Trusted(rule.IdentityReference) &&
                    (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0)
                    throw new IOException("Untrusted ICS log permissions");
            return; // Never broaden or replace the lease directory's ACL.
        }
        var restricted = new DirectorySecurity(); restricted.SetAccessRuleProtection(true, false);
        restricted.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            restricted.AddAccessRule(new(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.Create(restricted);
    }
    private static void CheckFile(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists && ((file.Attributes & FileAttributes.ReparsePoint) != 0 || !Trusted(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))))
            throw new IOException("Untrusted ICS log file");
    }
}

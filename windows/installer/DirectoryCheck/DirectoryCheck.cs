using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using WixToolset.Dtf.WindowsInstaller;
using FileAttributes = System.IO.FileAttributes;

namespace Tarvis.Installer;

public static class DirectoryCheck
{
    [CustomAction]
    public static ActionResult CheckInstallDirectory(Session session)
    {
        string path = session["INSTALLFOLDER"];
        string? conflict = FindConflict(path, session);
        if (conflict == null) return ActionResult.Success;

        session.Log("TARVIS_INSTALL_DIRECTORY_BLOCKED: " + conflict);
        session["TARVISINSTALLDIRBLOCKED"] = conflict;
        return ActionResult.Success;
    }

    internal static readonly string[] RuntimeDirectories = { "app", "cli", "service" };

    private static string? FindConflict(string path, Session session)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Program Files\\TARVIS";
        try
        {
            var directory = new DirectoryInfo(path);
            for (DirectoryInfo? parent = directory.Parent; parent != null; parent = parent.Parent)
                if ((File.GetAttributes(parent.FullName) & FileAttributes.ReparsePoint) != 0)
                    return parent.FullName;

            if (!TryGetAttributes(directory.FullName, out FileAttributes attributes)) return null;
            if (!IsOrdinaryDirectory(attributes) || !HasProtectedAccess(directory)) return directory.FullName;

            // The MSI installs only into these runtime directories. Other files
            // in the protected root, such as diagnostic archives, are left alone.
            var packageNames = new Lazy<HashSet<string>>(() => PackageFileNames(session));
            foreach (string name in RuntimeDirectories)
            {
                var runtime = new DirectoryInfo(Path.Combine(directory.FullName, name));
                if (!TryGetAttributes(runtime.FullName, out attributes)) continue;
                if (!IsOrdinaryDirectory(attributes)) return runtime.FullName;
                string? conflict = FindRuntimeConflict(runtime, packageNames);
                if (conflict != null) return conflict;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or SecurityException or InstallerException)
        {
            return path;
        }
    }

    private static string? FindRuntimeConflict(DirectoryInfo directory, Lazy<HashSet<string>> packageNames)
    {
        if (!HasProtectedAccess(directory)) return directory.FullName;
        foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) return entry.FullName;
            if (entry is DirectoryInfo child)
            {
                string? conflict = FindRuntimeConflict(child, packageNames);
                if (conflict != null) return conflict;
            }
            else if (!CanLeaveFile(entry.Name, packageNames)) return entry.FullName;
        }
        return null;
    }

    internal static bool CanLeaveFile(string name, Lazy<HashSet<string>> packageNames)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        return (extension is ".txt" or ".log" or ".bak" or ".dmp" or ".zip") && !packageNames.Value.Contains(name);
    }

    internal static HashSet<string> PackageFileNames(Session session)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var view = session.Database.OpenView("SELECT `FileName` FROM `File`");
        view.Execute();
        for (Record? record = view.Fetch(); record != null; record = view.Fetch())
            using (record)
                foreach (string name in record.GetString(1).Split('|')) names.Add(name);
        return names;
    }

    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        attributes = default;
        try { attributes = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsOrdinaryDirectory(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool HasProtectedAccess(DirectoryInfo directory)
    {
        var security = directory.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var owner = (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier));
        if (!IsSystemAccount(owner)) return false;

        const FileSystemRights change = FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            (FileSystemRights)0x50000000; // GENERIC_WRITE and GENERIC_ALL in inherited ACEs.
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & change) == 0) continue;
            var identity = (SecurityIdentifier)rule.IdentityReference;
            if (identity.IsWellKnown(WellKnownSidType.CreatorOwnerSid) && (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                continue;
            if (!IsSystemAccount(identity)) return false;
        }
        return true;
    }

    private static bool IsSystemAccount(SecurityIdentifier identity) =>
        identity.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        identity.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
        identity.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller
}

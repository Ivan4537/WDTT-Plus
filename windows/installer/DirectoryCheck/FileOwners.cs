using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using WixToolset.Dtf.WindowsInstaller;
using FileAttributes = System.IO.FileAttributes;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Tarvis.Installer;

public static partial class FileOwners
{
    private const int MoreData = 234;
    private const int ApplicationWaitMilliseconds = 2000;
    private const int ServiceWaitMilliseconds = 8000;
    private const uint ServiceApplication = 3;
    private const string ServiceName = "Tarvis.Service";
    private const string BusyMarker = "TARVIS_FILES_IN_USE: ";

    [CustomAction]
    public static ActionResult CheckFileOwners(Session session)
    {
        var timer = Stopwatch.StartNew();
        string root = Path.GetFullPath(session["INSTALLFOLDER"]);
        var packageNames = new Lazy<HashSet<string>>(() => DirectoryCheck.PackageFileNames(session));
        Stopwatch? waiting = null;
        while (true)
        {
            try
            {
                ProcessInfo[] outside = FindOwners(root, packageNames);
                if (outside.Length == 0) break;
                bool hasService = outside.Any(IsService);
                if (waiting == null)
                {
                    session.Log(hasService ? "TARVIS_FILES_WAIT: background service" : "TARVIS_FILES_WAIT: application");
                    waiting = Stopwatch.StartNew();
                }
                else if (waiting.ElapsedMilliseconds >= (hasService ? ServiceWaitMilliseconds : ApplicationWaitMilliseconds))
                {
                    if (hasService) session.Log("TARVIS_FILES_SERVICE_BLOCKED");
                    foreach (ProcessInfo owner in outside.Where(owner => !IsService(owner) && (owner.AppType is 1 or 2)).Take(6))
                    {
                        long started = ((long)(uint)owner.Process.Start.dwHighDateTime << 32) | (uint)owner.Process.Start.dwLowDateTime;
                        session.Log($"TARVIS_FILES_WINDOW: {owner.Process.Id} {started}");
                    }
                    string description = string.Join(", ", outside.OrderByDescending(IsService).Select(OwnerName).Distinct(StringComparer.OrdinalIgnoreCase).Take(6));
                    session.Log(BusyMarker + description);
                    session["TARVISBUSYFILEOWNERS"] = description;
                    return ActionResult.Success;
                }
            }
            catch (Exception error) when (error is Win32Exception or IOException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException or InstallerException)
            {
                if (timer.ElapsedMilliseconds >= ApplicationWaitMilliseconds)
                {
                    // Let Windows Installer handle the operation if our diagnostic
                    // failed. A scanner failure does not establish a file conflict.
                    session.Log("TARVIS_FILES_CHECK_FAILED: " + error.GetType().Name);
                    break;
                }
            }
            Thread.Sleep(250);
        }
        try { CloseInstalledDesktop(session, root); }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            session.Log("TARVIS_DESKTOP_CHECK_FAILED: " + error.GetType().Name);
            MarkDesktopBusy(session);
        }
        return ActionResult.Success;
    }

    private static ProcessInfo[] FindOwners(string root, Lazy<HashSet<string>> packageNames)
    {
        string[] files = DirectoryCheck.RuntimeDirectories.SelectMany(dir => Files(Path.Combine(root, dir)))
            .Where(path => !DirectoryCheck.CanLeaveFile(Path.GetFileName(path), packageNames) && IsPotentiallyBlocked(path)).ToArray();
        while (files.Length > 0)
        {
            ProcessInfo[] owners = OwnersOf(files).Where(owner => IsExternalOwner(owner, root)).ToArray();
            if (owners.Length == 0) return owners;

            // Restart Manager can return a snapshot taken before an application
            // closed its file. Recheck those files before treating it as a blocker.
            string[] remaining = files.Where(IsPotentiallyBlocked).ToArray();
            if (remaining.Length == files.Length) return owners;
            files = remaining;
        }
        return Array.Empty<ProcessInfo>();
    }

    private static ProcessInfo[] OwnersOf(string[] files)
    {
        // Use a separate session. Windows Installer handles its own services and applications.
        var key = new StringBuilder(33);
        RequireSuccess(RmStartSession(out uint handle, 0, key));
        try
        {
            RequireSuccess(RmRegisterResources(handle, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero));
            return Owners(handle);
        }
        finally { RmEndSession(handle); }
    }

    private static IEnumerable<string> Files(string root)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(root); }
        catch (FileNotFoundException) { yield break; }
        catch (DirectoryNotFoundException) { yield break; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Unexpected installed directory.");
        foreach (FileSystemInfo entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected link in installed directory.");
            if (entry is DirectoryInfo)
            {
                foreach (string child in Files(entry.FullName)) yield return child;
            }
            else yield return entry.FullName;
        }
    }

    private static bool IsPotentiallyBlocked(string path)
    {
        // MSI may both rewrite a file and rename it for rollback. Probe those
        // access rights without writing and without denying sharing ourselves.
        const uint deleteAndWriteData = 0x10002, shareAll = 7, openExisting = 3;
        using var file = CreateFileW(path, deleteAndWriteData, shareAll,
            IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        if (!file.IsInvalid) return false;
        int code = Marshal.GetLastWin32Error();
        if (code is 2 or 3) return false; // Removed concurrently.
        // Access denied can also be an image mapping. Ask Restart Manager to
        // resolve this rather than treating every read handle as a conflict.
        if (code is 5 or 32 or 33) return true;
        throw new Win32Exception(code);
    }

    private static ProcessInfo[] Owners(uint handle)
    {
        uint count = 0, reason = 0;
        ProcessInfo[]? buffer = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int result = RmGetList(handle, out uint needed, ref count, buffer, ref reason);
            if (result == 0)
                return count == 0 ? Array.Empty<ProcessInfo>() : buffer!.Take((int)count).ToArray();
            if (result != MoreData) throw new Win32Exception(result);
            if (needed == 0 || needed > 4096) break;
            count = needed;
            buffer = new ProcessInfo[count];
        }
        throw new IOException("Restart Manager could not obtain a stable list of file owners.");
    }

    private static bool IsExternalOwner(ProcessInfo owner, string root)
    {
        // Restart Manager may classify our LocalSystem service as an ordinary
        // process and omit ServiceName for a non-elevated MSI client. Query SCM
        // rather than requiring access to that process's protected handle.
        int serviceProcess = IsPackagedServicePath(root) ? ServiceProcessId() : 0;
        if (serviceProcess > 0 && (serviceProcess == owner.Process.Id || IsServiceChild(owner.Process.Id, serviceProcess)))
            return false;
        if (IsService(owner))
            return !IsPackagedService(owner, root);
        IntPtr handle = OpenProcess(0x1000, false, owner.Process.Id); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero)
            return Marshal.GetLastWin32Error() != 87; // Invalid PID means it has already exited.
        try
        {
            if (GetExitCodeProcess(handle, out uint exitCode) && exitCode != 259) return false; // STILL_ACTIVE
            if (GetProcessTimes(handle, out FileTime started, out _, out _, out _) &&
                (started.dwLowDateTime != owner.Process.Start.dwLowDateTime ||
                 started.dwHighDateTime != owner.Process.Start.dwHighDateTime)) return false;
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, path, ref length)) return true;
            string executable = path.ToString();
            return !new[] { @"app\Tarvis.App.exe", @"cli\tarvisctl.exe", @"service\Tarvis.Service.exe", @"service\tarvis-client.exe" }
                .Any(relative => string.Equals(executable, Path.Combine(root, relative), StringComparison.OrdinalIgnoreCase));
        }
        finally { CloseHandle(handle); }
    }

    private static bool IsService(ProcessInfo owner) =>
        owner.AppType == ServiceApplication || !string.IsNullOrWhiteSpace(owner.ServiceName);

    private static bool IsPackagedService(ProcessInfo owner, string root)
    {
        if (!string.Equals(owner.ServiceName, ServiceName, StringComparison.OrdinalIgnoreCase)) return false;
        return IsPackagedServicePath(root);
    }

    private static bool IsPackagedServicePath(string root)
    {
        using RegistryKey? service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
        string? image = (service?.GetValue("ImagePath") as string)?.Trim().Trim('"');
        // Only this registered executable is managed by the package's ServiceControl.
        return string.Equals(image, Path.Combine(root, @"service\Tarvis.Service.exe"), StringComparison.OrdinalIgnoreCase);
    }

    private static int ServiceProcessId()
    {
        IntPtr manager = OpenSCManagerW(null, null, 1); // SC_MANAGER_CONNECT
        if (manager == IntPtr.Zero) return 0;
        try
        {
            IntPtr service = OpenServiceW(manager, ServiceName, 4); // SERVICE_QUERY_STATUS
            if (service == IntPtr.Zero) return 0;
            try
            {
                return QueryServiceStatusEx(service, 0, out ServiceStatusProcess status,
                    Marshal.SizeOf<ServiceStatusProcess>(), out _) && status.CurrentState != 1
                    ? checked((int)status.ProcessId) : 0;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    private static bool IsServiceChild(int processId, int serviceProcess)
    {
        // The service starts the packaged transport and ICS helper itself. Ordinary users
        // cannot use its LocalSystem process as a parent for another process.
        using var snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        if (snapshot.IsInvalid) return false;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32FirstW(snapshot, ref entry)) return false;
        do
        {
            if (entry.ProcessId == processId)
                return entry.ParentProcessId == serviceProcess &&
                    (string.Equals(entry.Executable, "tarvis-client.exe", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entry.Executable, "Tarvis.Service.exe", StringComparison.OrdinalIgnoreCase));
        } while (Process32NextW(snapshot, ref entry));
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? Executable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode,
            ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    private static string OwnerName(ProcessInfo info)
    {
        string name = DisplayName(info.Name);
        if (IsService(info))
        {
            string service = DisplayName(info.ServiceName);
            if (name.Length == 0) name = service;
            if (name.Length == 0) return "фоновая служба (PID " + info.Process.Id + ")";
            return service.Length > 0 && !string.Equals(name, service, StringComparison.OrdinalIgnoreCase)
                ? $"служба «{name}» ({service})" : $"служба «{name}»";
        }
        return name.Length == 0 ? "PID " + info.Process.Id : name + " (PID " + info.Process.Id + ")";
    }

    private static string DisplayName(string? name) =>
        new string((name ?? "").Where(ch => !char.IsControl(ch)).Take(64).ToArray()).Trim();

    private static void RequireSuccess(int code)
    {
        if (code != 0) throw new Win32Exception(code);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int Id;
        public FileTime Start;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? ServiceName;
        public uint AppType, Status, SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint handle, int flags, StringBuilder sessionKey);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint handle, uint count, [In] string[] files,
        uint numberOfApplications, IntPtr applications, uint numberOfServices, IntPtr services);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint handle, out uint needed, ref uint count, [In, Out] ProcessInfo[]? owners, ref uint flags);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int level,
        out ServiceStatusProcess status, int size, out int needed);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr service);
    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string filename, uint desiredAccess, uint shareMode,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out FileTime start, out FileTime exit, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder filename, ref int length);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

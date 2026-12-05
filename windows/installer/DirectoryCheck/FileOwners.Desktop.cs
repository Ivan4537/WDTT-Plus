using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using WixToolset.Dtf.WindowsInstaller;
using Tarvis.Installation;

namespace Tarvis.Installer;

public static partial class FileOwners
{
    private const int DesktopWaitMilliseconds = 25000;

    private static void CloseInstalledDesktop(Session session, string root)
    {
        string executable = Path.Combine(root, @"app\Tarvis.App.exe");
        if (!File.Exists(executable)) return;

        var timer = Stopwatch.StartNew();
        var requested = new HashSet<(int Id, long Started)>();
        while (true)
        {
            var running = InstalledDesktops(executable);
            if (running.Count == 0) return;
            if (timer.ElapsedMilliseconds >= DesktopWaitMilliseconds)
            {
                MarkDesktopBusy(session);
                return;
            }

            var legacy = new List<UniqueProcess>();
            foreach (UniqueProcess process in running)
            {
                long started = StartTime(process);
                if (requested.Add((process.Id, started)) && !SignalDesktopExit(process.Id, started))
                    legacy.Add(process);
            }
            if (legacy.Count != 0) RequestRestartManagerExit(session, legacy.ToArray());
            Thread.Sleep(250);
        }
    }

    private static void MarkDesktopBusy(Session session)
    {
        session.Log("TARVIS_DESKTOP_BUSY");
        session["TARVISDESKTOPBUSY"] = "1";
    }

    private static List<UniqueProcess> InstalledDesktops(string executable)
    {
        var result = new List<UniqueProcess>();
        foreach (Process candidate in Process.GetProcessesByName("Tarvis.App"))
        {
            using (candidate)
            {
                int id = candidate.Id;
                IntPtr handle = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
                if (handle == IntPtr.Zero) continue;
                try
                {
                    var path = new StringBuilder(32768);
                    int length = path.Capacity;
                    if (QueryFullProcessImageNameW(handle, 0, path, ref length) &&
                        string.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase) &&
                        GetProcessTimes(handle, out var started, out _, out _, out _) &&
                        GetExitCodeProcess(handle, out uint exitCode) && exitCode == 259)
                        result.Add(new UniqueProcess { Id = id, Start = started });
                }
                finally { CloseHandle(handle); }
            }
        }
        return result;
    }

    private static long StartTime(UniqueProcess process) =>
        ((long)(uint)process.Start.dwHighDateTime << 32) | (uint)process.Start.dwLowDateTime;

    private static bool SignalDesktopExit(int processId, long started)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(InstallerExitEvent.Name(processId, started), EventWaitHandleRights.Modify);
            return signal.Set();
        }
        catch (Exception error) when (error is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        { return false; }
    }

    private static void RequestRestartManagerExit(Session session, UniqueProcess[] processes)
    {
        // Older versions support Windows session-end notices. Register only the
        // verified desktop processes, so other owners of shared files are left alone.
        var key = new StringBuilder(33);
        int result = RmStartSession(out uint handle, 0, key);
        if (result == 0)
        {
            try
            {
                result = RmRegisterProcesses(handle, 0, IntPtr.Zero, (uint)processes.Length, processes, 0, IntPtr.Zero);
                if (result == 0) result = RmShutdown(handle, 0, IntPtr.Zero);
            }
            finally { RmEndSession(handle); }
        }
        if (result != 0) session.Log("TARVIS_DESKTOP_RESTART_MANAGER: " + result);
    }

    [DllImport("rstrtmgr.dll", EntryPoint = "RmRegisterResources", ExactSpelling = true)]
    private static extern int RmRegisterProcesses(uint handle, uint fileCount, IntPtr files,
        uint processCount, [In] UniqueProcess[] processes, uint serviceCount, IntPtr services);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmShutdown(uint handle, uint flags, IntPtr callback);
}

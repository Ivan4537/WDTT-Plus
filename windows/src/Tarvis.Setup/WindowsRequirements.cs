using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Tarvis.Setup;

internal static class WindowsRequirements
{
    private const string WebViewKey = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    internal static SetupRequirements Inspect(string sid) => new(OperatingSystem.IsWindows(),
        Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture == Architecture.X64,
        Service("msiserver"), Service("BFE"), WebViewVersion(sid));

    internal static string? WebViewVersion(string sid)
    {
        Version? best = null;
        // Проверяем пользователя приложения, а не HKCU другого администратора после UAC.
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.Users })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(hive == RegistryHive.Users ? sid + "\\" + WebViewKey : WebViewKey);
            if (key?.GetValue("pv") is string text && Version.TryParse(text, out var version) &&
                version.Revision >= 0 && (best == null || version > best)) best = version;
        }
        return best?.ToString();
    }

    internal static SetupService Service(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        if (key == null) return new(false, false, false);
        bool disabled = key.GetValue("Start") is int start && start == 4;
        nint manager = OpenSCManager(null, null, 1);
        if (manager == 0) throw new SetupFailure(1603, "Windows не разрешила проверить службы. Обратитесь к администратору компьютера.");
        try
        {
            nint service = OpenService(manager, name, 4);
            if (service == 0) throw new SetupFailure(1603, "Не удалось проверить службу " + name + ". Проверьте разрешения Windows.");
            try
            {
                if (!QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<ServiceStatus>(), out _))
                    throw new SetupFailure(1603, "Не удалось получить состояние службы " + name + ".");
                return new(true, status.State == 4, disabled);
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public uint Type, State, Controls, Win32Exit, ServiceExit, CheckPoint, WaitHint, Process, Flags; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(nint service, int level, out ServiceStatus status, int size, out int needed);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}

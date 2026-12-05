using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;

namespace Tarvis.Service;

// MSI запускает этот режим из защищённого Program Files от SYSTEM. Он работает
// только с нашей службой: без параметров имени, путей, аккаунтов и команд оболочки.
internal static class InstallerServicePolicy
{
    internal static int Configure(bool rollback)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!identity.User!.IsWellKnown(WellKnownSidType.LocalSystemSid)) return 2;
            using var service = new ServiceController("Tarvis.Service");
            bool restart = rollback && service.Status != ServiceControllerStatus.Stopped;
            if (restart)
            {
                if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
            var info = new ServiceSidInfo { Type = 1 }; // SERVICE_SID_TYPE_UNRESTRICTED
            using var handle = service.ServiceHandle;
            if (!ChangeServiceConfig2W(handle, 5, ref info)) // SERVICE_CONFIG_SERVICE_SID_INFO
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (restart)
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            return 0;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Не удалось восстановить настройки службы TARVIS.");
            return 1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceSidInfo { internal uint Type; }

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(SafeHandle service, uint level, ref ServiceSidInfo info);
}

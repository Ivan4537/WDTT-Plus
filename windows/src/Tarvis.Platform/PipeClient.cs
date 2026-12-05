using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Tarvis.Protocol;
using Tarvis.Core;
using Microsoft.Win32;

namespace Tarvis.Platform;

public sealed class PipeClient
{
    public async Task<RpcResponse> CallAsync(RpcRequest request, CancellationToken token = default)
    {
        if (IsConfiguredForAnotherUser()) throw new LocalServiceAccessException("service_other_user");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var pipe = new NamedPipeClientStream(".", PipeProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync(deadline.Token); }
        catch (UnauthorizedAccessException) { throw new LocalServiceAccessException("service_access_denied"); }
        // An attacker can create a pipe while the service is stopped. Verify SCM
        // identity BEFORE writing credentials, not merely the pipe's ACL/name.
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pipePid) || pipePid == 0 || pipePid != ServiceProcessId())
            throw new LocalServiceAccessException("service_untrusted");
        await PipeProtocol.WriteAsync(pipe, request, deadline.Token);
        RpcResponse response = await PipeProtocol.ReadAsync<RpcResponse>(pipe, deadline.Token);
        if (response.Version != PipeProtocol.Version || response.Id != request.Id) throw new InvalidDataException("IPC version/correlation mismatch");
        return response;
    }
    // Only a valid machine policy proves this process cannot own the service.
    // Missing/unreadable policy is unknown, never permission to skip stopping it.
    public static bool IsConfiguredForAnotherUser()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SOFTWARE\Tarvis");
            if (key?.GetValue("AllowInteractiveUsers") is int value && value == 1) return false;
            if (key?.GetValue("AuthorizedUserSid") is not string text) return false;
            var authorized = new SecurityIdentifier(text);
            using var current = WindowsIdentity.GetCurrent();
            return authorized.IsAccountSid() && current.User != null && !current.User.IsWellKnown(WellKnownSidType.LocalSystemSid) && !authorized.Equals(current.User);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException)
        { return false; }
    }
    private static uint ServiceProcessId()
    {
        nint manager = OpenSCManager(null, null, 1);
        if (manager == 0) throw new Win32Exception();
        try
        {
            nint service = OpenService(manager, "Tarvis.Service", 4);
            if (service == 0) throw new Win32Exception();
            try
            {
                if (!QueryServiceStatusEx(service, 0, out ServiceStatusProcess status, Marshal.SizeOf<ServiceStatusProcess>(), out _)) throw new Win32Exception();
                return status.CurrentState is 2 or 4 ? status.ProcessId : 0;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
    // Missing/stopped is conclusive. Access errors and transitional states are
    // not proof that the VPN stopped, so an explicit exit must keep its owner.
    public static bool IsServiceStopped()
    {
        nint manager = OpenSCManager(null, null, 1);
        if (manager == 0) return false;
        try
        {
            nint service = OpenService(manager, "Tarvis.Service", 4);
            if (service == 0) return Marshal.GetLastWin32Error() == 1060;
            try { return QueryServiceStatusEx(service, 0, out ServiceStatusProcess status, Marshal.SizeOf<ServiceStatusProcess>(), out _) && status.CurrentState == 1; }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryServiceStatusEx(nint service, int level, out ServiceStatusProcess status, int size, out int needed);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseServiceHandle(nint handle);
}

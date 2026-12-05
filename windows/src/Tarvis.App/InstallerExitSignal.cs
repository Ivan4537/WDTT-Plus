using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.UI.Dispatching;
using Tarvis.Installation;

namespace Tarvis.App;

internal sealed class InstallerExitSignal : IDisposable
{
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle registration;

    internal InstallerExitSignal(DispatcherQueue dispatcher, Action onExit)
    {
        using var process = Process.GetCurrentProcess();
        using var user = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        var security = new EventWaitHandleSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new(user.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        foreach (var account in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new(new SecurityIdentifier(account, null), EventWaitHandleRights.Modify, AccessControlType.Allow));

        string name = InstallerExitEvent.Name(process.Id, process.StartTime.ToFileTimeUtc());
        signal = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out bool created, security);
        if (!created)
        {
            signal.Dispose();
            throw new IOException("Installer exit signal already exists.");
        }
        try
        {
            registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => dispatcher.TryEnqueue(() => onExit()),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch
        {
            signal.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        registration.Unregister(null);
        signal.Dispose();
    }
}

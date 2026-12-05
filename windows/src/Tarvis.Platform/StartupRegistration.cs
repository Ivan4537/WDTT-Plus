using Microsoft.Win32;

namespace Tarvis.Platform;

// Per-user logon registration. Connection policy is handled by the application.
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TARVIS";
    private static string Command => "\"" + Path.Combine(AppContext.BaseDirectory, "Tarvis.App.exe") + "\" --startup";
    public static bool Enabled
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(Name) is string value && value == Command; }
    }
    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
            ?? throw new IOException("Startup preference unavailable");
        if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
        else key.DeleteValue(Name, throwOnMissingValue: false);
        if (Enabled != enabled) throw new IOException("Startup preference was not saved");
    }
}

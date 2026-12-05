using System.Runtime.InteropServices;
using System.Text.Json;

namespace Tarvis.Core;

public static class WindowsDeviceMetadata
{
    // Generic name works with older servers. Do not send the computer name,
    // user name, MAC, hardware serials, or identifiers of the OS installation.
    public static string Create() => JsonSerializer.Serialize(new
    {
        name = "Windows", platform = "windows", os_version = Environment.OSVersion.Version.ToString(),
        arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        app_version = typeof(WindowsDeviceMetadata).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion
    });
}

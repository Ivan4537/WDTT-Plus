using System.Net.NetworkInformation;
using System.Security;
using Microsoft.Win32;
using Tarvis.Core;

namespace Tarvis.App;

internal static class HotspotDeviceNames
{
    private const string RegistryPath = @"Software\Tarvis\HotspotDeviceNames";
    internal const int NameLimit = 64;

    internal static string? Key(string mac)
    {
        if (!PhysicalAddress.TryParse(mac.Trim(), out var address)) return null;
        byte[] bytes = address.GetAddressBytes();
        return bytes.Length == 6 && (bytes[0] & 1) == 0 && bytes.Any(value => value != 0) ? address.ToString() : null;
    }

    internal static string? Read(string? key)
    {
        if (key == null) return null;
        try
        {
            using var names = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return names?.GetValue(key) is string { Length: > 0 and <= NameLimit } name ? name : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    internal static void Save(string key, string name)
    {
        try
        {
            using var names = Registry.CurrentUser.CreateSubKey(RegistryPath);
            if (name.Length == 0) names.DeleteValue(key, throwOnMissingValue: false);
            else names.SetValue(key, name, RegistryValueKind.String);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        { throw new ProfileEditException("Windows не удалось сохранить имя устройства."); }
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tarvis.Core;

namespace Tarvis.Platform;

// Only the protected, opt-in diagnostic log receives these details. They must
// never be sent over the service RPC or included in ordinary UI messages.
internal static class IcsErrorDetails
{
    internal static object Capture(Exception error)
    {
        // This must precede logging, identity lookup and every other COM call.
        // The CLR may already have consumed IErrorInfo into COMException.
        object? native = OperatingSystem.IsWindows() ? CaptureNative() : null;
        var chain = new List<object>();
        for (Exception? current = error; current != null && chain.Count < 8; current = current.InnerException)
            chain.Add(new
            {
                type = current.GetType().FullName, hresult = $"0x{current.HResult:X8}",
                code = current is ProfileEditException profile ? profile.Code : null,
                message = current is COMException or Win32Exception ? Clean(current.Message) : null,
                source = current is COMException or Win32Exception ? Clean(current.Source) : null,
                native_error = current is Win32Exception win32 ? win32.NativeErrorCode : (int?)null,
                method = current.TargetSite?.DeclaringType?.FullName + "." + current.TargetSite?.Name
            });
        return new { exceptions = chain, error_info = native };
    }

    internal static string? Clean(string? value)
    {
        if (value == null) return null;
        // No profile data is supplied here. Bound external system text before
        // regex processing; strip URL/credential patterns and control chars.
        return new Redactor([]).CleanPresentation(value[..Math.Min(value.Length, 8192)]);
    }

    [SupportedOSPlatform("windows")]
    private static object CaptureNative()
    {
        IErrorInfo? info = null;
        int result = 1;
        try
        {
            result = GetErrorInfo(0, out info);
            if (result != 0 || info == null)
                return new { get_hresult = $"0x{result:X8}", available = false,
                    note = "No thread error object; CLR exception may contain the original description" };
            int guidResult = info.GetGUID(out var guid);
            int sourceResult = info.GetSource(out var source);
            int descriptionResult = info.GetDescription(out var description);
            return new { get_hresult = $"0x{result:X8}", available = true,
                interface_id = guidResult == 0 ? guid.ToString("D") : null,
                source_hresult = $"0x{sourceResult:X8}", source = sourceResult == 0 ? Clean(source) : null,
                description_hresult = $"0x{descriptionResult:X8}", description = descriptionResult == 0 ? Clean(description) : null };
        }
        catch (Exception failure) { return new { get_hresult = $"0x{result:X8}", capture_hresult = $"0x{failure.HResult:X8}" }; }
        finally
        {
            if (info != null)
            {
                // GetErrorInfo clears the thread slot. Preserve it for any
                // caller which inspects the same failure after our catch.
                try { _ = SetErrorInfo(0, info); } catch { }
                try { Marshal.ReleaseComObject(info); } catch { }
            }
        }
    }

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int GetErrorInfo(uint reserved, [MarshalAs(UnmanagedType.Interface)] out IErrorInfo? info);
    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int SetErrorInfo(uint reserved, [MarshalAs(UnmanagedType.Interface)] IErrorInfo info);
    [ComImport, Guid("1CF2B120-547D-101B-8E65-08002B2BD119"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IErrorInfo
    {
        [PreserveSig] int GetGUID(out Guid guid);
        [PreserveSig] int GetSource([MarshalAs(UnmanagedType.BStr)] out string source);
        [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.BStr)] out string description);
        [PreserveSig] int GetHelpFile([MarshalAs(UnmanagedType.BStr)] out string helpFile);
        [PreserveSig] int GetHelpContext(out uint context);
    }
}

using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tarvis.Platform;

// Only for the isolated ICS client process, before the first COM activation.
// The ICS API needs impersonation, rather than the machine-dependent implicit
// COM defaults. This changes no DCOM policy, registry or service permissions.
internal sealed class IcsComSecurity : IDisposable
{
    private bool initialized;
    internal static IcsComSecurity Initialize(bool singleThreaded = false)
    {
        var scope = new IcsComSecurity();
        int result = CoInitializeEx(0, singleThreaded ? 2u : 0u);
        Marshal.ThrowExceptionForHR(result);
        scope.initialized = true;
        try
        {
            // An absolute descriptor is required by CoInitializeSecurity.
            // Allow only authenticated local system/service/admin callbacks;
            // do not use the permissive NULL descriptor from the old sample.
            var source = new RawSecurityDescriptor("O:SYG:SYD:(A;;0x3;;;SY)(A;;0x3;;;BA)(A;;0x3;;;LS)(A;;0x3;;;NS)");
            nint owner = 0, group = 0, acl = 0;
            try
            {
                owner = Copy(source.Owner!); group = Copy(source.Group!);
                byte[] bytes = new byte[source.DiscretionaryAcl!.BinaryLength];
                source.DiscretionaryAcl.GetBinaryForm(bytes, 0);
                acl = Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes, 0, acl, bytes.Length);
                var descriptor = new SecurityDescriptor { Revision = 1, Control = 4, Owner = owner, Group = group, Dacl = acl };
                // Packet privacy also meets current DCOM integrity requirements.
                result = CoInitializeSecurity(ref descriptor, -1, 0, 0, 6, 3, 0, 0, 0);
                Marshal.ThrowExceptionForHR(result); // A fresh helper must own initialization.
            }
            finally
            {
                if (acl != 0) Marshal.FreeHGlobal(acl);
                if (group != 0) Marshal.FreeHGlobal(group);
                if (owner != 0) Marshal.FreeHGlobal(owner);
            }
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }
    private static nint Copy(SecurityIdentifier sid)
    {
        byte[] bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        nint result = Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes, 0, result, bytes.Length); return result;
    }
    public void Dispose()
    {
        if (initialized) { initialized = false; CoUninitialize(); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityDescriptor
    {
        internal byte Revision, Reserved;
        internal ushort Control;
        internal nint Owner, Group, Sacl, Dacl;
    }
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoInitializeSecurity(ref SecurityDescriptor descriptor, int services,
        nint authenticationServices, nint reserved, uint authenticationLevel, uint impersonationLevel, nint authenticationList, uint capabilities, nint reserved3);
}

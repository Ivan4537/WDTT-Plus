using System.Runtime.InteropServices;

namespace Tarvis.Platform;

// Runtime activation keeps Windows 10 1809 support. These optional methods
// were added in 19041. Run only in the bounded ICS helper, never on the UI.
internal static class HotspotPowerSettings
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReadTimeout(nint self, out byte enabled);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ChangeTimeout(nint self);
    [DllImport("combase.dll")] private static extern int RoInitialize(uint type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, uint length, out nint value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    internal static bool Invoke(bool? enabled)
    {
        const string name = "Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager";
        var iid = new Guid("b3b9f9d0-ebff-46a4-a847-d663d8b0977e");
        int initialized = RoInitialize(1);
        if (initialized < 0 && initialized != unchecked((int)0x80010106)) Marshal.ThrowExceptionForHR(initialized);
        nint text = 0, factory = 0;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out text));
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, in iid, out factory));
            nint table = Marshal.ReadIntPtr(factory);
            // IInspectable occupies slots 0..5; statics4 read/enable/disable
            // are slots 6/7/9 (8 and 10 are their async counterparts).
            if (enabled.HasValue)
            {
                var change = Marshal.GetDelegateForFunctionPointer<ChangeTimeout>(Marshal.ReadIntPtr(table, (enabled.Value ? 7 : 9) * nint.Size));
                Marshal.ThrowExceptionForHR(change(factory));
            }
            var read = Marshal.GetDelegateForFunctionPointer<ReadTimeout>(Marshal.ReadIntPtr(table, 6 * nint.Size));
            Marshal.ThrowExceptionForHR(read(factory, out byte result));
            return result != 0;
        }
        finally
        {
            if (factory != 0) Marshal.Release(factory);
            if (text != 0) WindowsDeleteString(text);
            if (initialized >= 0) RoUninitialize();
        }
    }
}

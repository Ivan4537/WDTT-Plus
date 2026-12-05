using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Tarvis.App;

// Keep a logon launch invisible until the user explicitly opens the app.
// WinUI/window-manager show requests can arrive after the constructor returns;
// hiding once after construction does not suppress those deferred requests.
internal sealed class StartupWindowVisibility : IDisposable
{
    private readonly nint window;
    private readonly Subclass callback;
    private bool disposed;
    internal StartupWindowVisibility(nint window)
    {
        this.window = window;
        callback = Handle;
        if (!SetWindowSubclass(window, callback, 2, 0)) throw new Win32Exception();
    }
    private nint Handle(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (!disposed && message == 0x0046 && lParam != 0) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPosition>(lParam);
            if ((position.Flags & 0x0040) != 0) // SWP_SHOWWINDOW
            {
                position.Flags = (position.Flags & ~0x0040u) | 0x0080u; // SWP_HIDEWINDOW
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        _ = RemoveWindowSubclass(window, callback, 2);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition { public nint Window, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    private delegate nint Subclass(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, Subclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, Subclass callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}

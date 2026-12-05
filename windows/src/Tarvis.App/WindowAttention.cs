using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Tarvis.App;

internal static class WindowAttention
{
    internal static void AllowRedirect(uint processId) => _ = AllowSetForegroundWindow(processId);
    internal static bool IsDisplayed(Window window) => window.AppWindow.IsVisible && !IsIconic(WinRT.Interop.WindowNative.GetWindowHandle(window));
    internal static void Show(Window window)
    {
        if (window is MainWindow main) main.AllowForegroundPresentation();
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        window.AppWindow.Show();
        if (IsIconic(handle)) _ = ShowWindow(handle, 9); // SW_RESTORE
        window.Activate();
        if (window is MainWindow shown) shown.RestoreInitialWindowPresentation();
        _ = SetForegroundWindow(handle);
        if (GetForegroundWindow() != handle)
        {
            var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = 3, Count = 3, Timeout = 0 };
            _ = FlashWindowEx(ref flash);
        }
    }
    internal static void Clear(Window window)
    {
        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = WinRT.Interop.WindowNative.GetWindowHandle(window) };
        _ = FlashWindowEx(ref flash);
    }
    [StructLayout(LayoutKind.Sequential)] private struct FlashInfo { public uint Size; public nint Window; public uint Flags, Count, Timeout; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FlashWindowEx(ref FlashInfo info);
}

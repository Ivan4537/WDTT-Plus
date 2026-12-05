using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private const string PlacementKey = "Software\\Tarvis\\Appearance";
    private WindowLayoutPreference? normalWindowLayout, writtenWindowLayout;
    private bool windowPlacementReady, maximizeOnFirstShow;

    private void InitializeWindowPlacement()
    {
        WindowLayoutPreference? saved = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PlacementKey);
            if (key?.GetValue("WindowPlacement") is string { Length: <= 2048 } json)
            {
                var value = JsonSerializer.Deserialize<WindowLayoutPreference>(json, new JsonSerializerOptions { MaxDepth = 4 });
                if (value?.Valid == true) saved = value;
            }
        }
        catch { /* A missing/damaged UI preference must not prevent launching. */ }

        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        nint target = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        if (saved != null)
        {
            MonitorCallback find = (nint monitor, nint dc, ref NativeRect rect, nint data) =>
            {
                if (ReadMonitor(monitor) is { } info && info.Device == saved.Monitor) target = monitor;
                return true;
            };
            _ = EnumDisplayMonitors(0, 0, find, 0);
        }
        if (ReadMonitor(target) is not { } display) return;
        var work = WorkBounds(display.Work);
        // Moving the not-yet-visible window onto its target monitor lets Windows
        // apply that monitor's actual DPI before measuring non-client borders.
        AppWindow.MoveAndResize(new(work.X, work.Y, work.Width, work.Height));
        double scale = WindowScale(hwnd);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Min(work.Width, Math.Ceiling(WindowLayout.MinimumWidth * scale));
            presenter.PreferredMinimumHeight = (int)Math.Min(work.Height, Math.Ceiling(WindowLayout.MinimumHeight * scale));
        }
        double frame = (AppWindow.Size.Width - AppWindow.ClientSize.Width) / scale;
        double preferredWidth = navigation.ExpandedModeThresholdWidth + body.Padding.Left + body.Padding.Right + frame;
        var bounds = WindowLayout.Restore(saved, work, scale, preferredWidth);
        AppWindow.MoveAndResize(new(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        normalWindowLayout = WindowLayout.Capture(bounds, work, scale, display.Device);
        maximizeOnFirstShow = saved?.Maximized == true;
        Activated += (_, args) =>
        {
            if (startupVisibility != null || windowPlacementReady || args.WindowActivationState == WindowActivationState.Deactivated) return;
            // Do not maximize before activation: doing so can show a window
            // during construction, including a background logon launch.
            RestoreInitialWindowPresentation();
        };
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange) SaveWindowPlacement();
        };
        AppWindow.Closing += (_, _) => SaveWindowPlacement();
    }

    internal void RestoreInitialWindowPresentation()
    {
        if (windowPlacementReady || startupVisibility != null) return;
        // A hidden tray owner can already be active when it is first shown,
        // so explicit opening must also restore the saved presenter state.
        windowPlacementReady = true;
        if (maximizeOnFirstShow && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    private void SaveWindowPlacement()
    {
        if (!windowPlacementReady || !AppWindow.IsVisible || AppWindow.Presenter is not OverlappedPresenter) return;
        try
        {
            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (IsIconic(hwnd)) return;
            if (ReadMonitor(MonitorFromWindow(hwnd, 2)) is not { } display) return;
            bool maximized = IsZoomed(hwnd);
            if (!maximized)
            {
                var position = AppWindow.Position; var size = AppWindow.Size;
                normalWindowLayout = WindowLayout.Capture(new(position.X, position.Y, size.Width, size.Height),
                    WorkBounds(display.Work), WindowScale(hwnd), display.Device);
            }
            if (normalWindowLayout is not { Valid: true } normal) return;
            var value = normal with { Maximized = maximized, Monitor = display.Device };
            if (value == writtenWindowLayout) return;
            // Persist one small non-secret registry value as geometry changes,
            // not only on Closed: Task Manager termination never raises Closed.
            using var key = Registry.CurrentUser.CreateSubKey(PlacementKey);
            key.SetValue("WindowPlacement", JsonSerializer.Serialize(value), RegistryValueKind.String);
            writtenWindowLayout = value;
        }
        catch { /* UI preferences must never break resizing, hiding or exiting. */ }
    }

    private static double WindowScale(nint hwnd) => Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
    private static WindowBounds WorkBounds(NativeRect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    private static MonitorInfo? ReadMonitor(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
        return GetMonitorInfo(monitor, ref info) ? info : null;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size; public NativeRect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, ref NativeRect rect, nint data);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
}

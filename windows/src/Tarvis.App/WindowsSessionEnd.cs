using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Tarvis.App;

internal sealed class WindowsSessionEnd : IDisposable
{
    private readonly nint window;
    private readonly Subclass callback;
    private readonly Action<bool> query;
    private readonly Action<bool, bool> end;
    private bool disposed;
    internal WindowsSessionEnd(nint window, Action<bool> query, Action<bool, bool> end)
    {
        this.window = window; this.query = query; this.end = end; callback = Handle;
        if (!SetWindowSubclass(window, callback, 3, 0)) throw new Win32Exception();
    }
    private nint Handle(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (!disposed)
        {
            try
            {
                bool applicationOnly = (lParam.ToInt64() & 1) != 0; // ENDSESSION_CLOSEAPP: installer/Restart Manager.
                if (message == 0x0011) { query(applicationOnly); return 1; } // WM_QUERYENDSESSION
                if (message == 0x0016) { end(wParam != 0, applicationOnly); return 0; } // WM_ENDSESSION
            }
            catch (Exception error)
            {
                Tarvis.Platform.FailureLog.Record(error, Tarvis.Core.FailureArea.Operation, "application_error", new("Подготовить завершение сеанса Windows", "Настройки", null, "error"));
                if (message == 0x0011) return 1; // Never prevent Windows shutdown because preferences could not be saved.
            }
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    { if (disposed) return; disposed = true; _ = RemoveWindowSubclass(window, callback, 3); }
    private delegate nint Subclass(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, Subclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, Subclass callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}

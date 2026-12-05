using System.Runtime.InteropServices;

namespace Tarvis.App;

// HMENU has no per-item tooltip property. Use one native tracking tooltip,
// owned only for the lifetime of the popup; it never takes keyboard focus.
internal sealed class TrayMenuTooltip : IDisposable
{
    private readonly nint owner, menu, tip;
    private readonly IReadOnlyDictionary<uint, (int Position, string Text)> help;
    private ToolInfo tool;
    private uint selected;
    private bool visible, disposed;
    private Rect item;

    private TrayMenuTooltip(nint owner, nint menu, IReadOnlyDictionary<uint, (int Position, string Text)> help)
    {
        this.owner = owner; this.menu = menu; this.help = help;
        var controls = new CommonControls { Size = (uint)Marshal.SizeOf<CommonControls>(), Classes = 4 };
        if (!InitCommonControlsEx(ref controls)) throw new InvalidOperationException();
        tip = CreateWindowEx(0x08000008, "tooltips_class32", null, 0x80000003, 0, 0, 0, 0, owner, 0, 0, 0);
        if (tip == 0) throw new InvalidOperationException();
        // V2 is understood by both system comctl32 and version 6. The optional
        // trailing Reserved field belongs to V3 and makes ADDTOOL fail on V5.
        tool = new() { Size = (uint)Marshal.OffsetOf<ToolInfo>(nameof(ToolInfo.Reserved)).ToInt32(), Flags = 0x20 | 0x80, Window = owner, Id = 1 };
        if (SendTool(tip, 0x432, 0, ref tool) == 0) { DestroyWindow(tip); throw new InvalidOperationException(); }
        SendMessage(tip, 0x418, 0, (nint)(360 * Math.Max(96, GetDpiForWindow(owner)) / 96));
    }

    public static TrayMenuTooltip? TryCreate(nint owner, nint menu, IReadOnlyDictionary<uint, (int Position, string Text)> help)
    {
        try { return new(owner, menu, help); } catch { return null; }
    }

    public bool Handle(uint message, nuint wParam, nint lParam)
    {
        if (disposed) return false;
        if (message == 0x11F) // WM_MENUSELECT, including disabled items.
        {
            uint id = (uint)(wParam & 0xffff), flags = (uint)((wParam >> 16) & 0xffff);
            if (lParam != menu || (flags & 0x810) != 0 || !help.TryGetValue(id, out var entry)) { Reset(); return false; }
            if (selected == id) return false;
            Reset();
            // A popup has its own window; the hidden application window is
            // its owner, not the window containing its menu items.
            if (!GetMenuItemRect(0, menu, (uint)entry.Position, out item)) return false;
            selected = id;
            Show(entry.Text);
        }
        return false;
    }

    private void Show(string text)
    {
        nint previous = tool.Text;
        tool.Text = Marshal.StringToHGlobalUni(text);
        SendTool(tip, 0x439, 0, ref tool); // TTM_UPDATETIPTEXTW retains the text pointer.
        if (previous != 0) Marshal.FreeHGlobal(previous);
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromRect(ref item, 2), ref monitor);
        int gap = (int)(8 * Math.Max(96, GetDpiForWindow(owner)) / 96);
        int widthLimit = (int)(360 * Math.Max(96, GetDpiForWindow(owner)) / 96);
        int x = item.Right + gap;
        if (x + widthLimit > monitor.Work.Right) x = item.Left - widthLimit - gap;
        Position(Math.Max(monitor.Work.Left, x), item.Top);
        SendTool(tip, 0x411, 1, ref tool); // TTM_TRACKACTIVATE
        visible = true;
        // Read the actual window after activation. GETBUBBLESIZE can crash
        // system comctl32 when no tracking tool has been activated yet.
        if (GetWindowRect(tip, out var bounds))
        {
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            x = item.Right + gap;
            if (x + width > monitor.Work.Right) x = item.Left - width - gap;
            int y = Math.Max(monitor.Work.Top, Math.Min(item.Top, monitor.Work.Bottom - height));
            Position(Math.Max(monitor.Work.Left, x), y);
        }
    }
    private void Position(int x, int y) =>
        SendMessage(tip, 0x412, 0, (nint)((x & 0xffff) | ((y & 0xffff) << 16)));

    private void Reset()
    {
        if (visible) SendTool(tip, 0x411, 0, ref tool);
        selected = 0; visible = false;
    }
    public void Dispose()
    {
        if (disposed) return;
        Reset(); disposed = true; DestroyWindow(tip);
        if (tool.Text != 0) { Marshal.FreeHGlobal(tool.Text); tool.Text = 0; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct ToolInfo
    {
        public uint Size, Flags; public nint Window; public nuint Id; public Rect Rect;
        public nint Instance, Text, Param, Reserved;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CommonControls { public uint Size, Classes; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public Rect Bounds, Work; public uint Flags; }
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint extended, string name, string? title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendTool(nint window, uint message, nuint wParam, ref ToolInfo info);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMenuItemRect(nint window, nint menu, uint position, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InitCommonControlsEx(ref CommonControls controls);
}

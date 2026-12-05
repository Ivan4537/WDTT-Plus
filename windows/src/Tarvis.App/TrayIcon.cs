using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Tarvis.Core;

namespace Tarvis.App;

// Shell presence is a capability: absence on Server must not affect networking.
internal sealed class TrayIcon : IDisposable
{
    private readonly nint window;
    private readonly nint icon;
    private readonly Dictionary<TrayIndicator, nint> statusIcons = [];
    private nint currentIcon;
    private readonly Subclass callback;
    private readonly Action open, exit, captcha;
    private readonly Action<TrayConnectionAction> connection;
    private readonly Action<int> select;
    private readonly Action<string> optionalAction;
    private readonly Func<string, string> optionalGlyph;
    private bool added;
    private bool disposed;
    private TrayPresentation? presentation;
    private TrayMenuTooltip? menuTooltip;
    private string tooltip = "TARVIS";
    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private const uint Message = 0x8001;
    private TrayIcon(Window owner, Action open, Action<TrayConnectionAction> connection, Action<int> select, Action exit, Action<string> optionalAction, Func<string, string> optionalGlyph, Action captcha)
    {
        this.open = open; this.connection = connection; this.select = select; this.exit = exit; this.captcha = captcha;
        this.optionalAction = optionalAction; this.optionalGlyph = optionalGlyph;
        window = WinRT.Interop.WindowNative.GetWindowHandle(owner); callback = Handle;
        icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "Tarvis.ico"), 1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10);
        if (icon == 0) throw new InvalidOperationException();
        currentIcon = icon;
        if (!SetWindowSubclass(window, callback, 1, 0)) { DestroyIcon(icon); throw new InvalidOperationException(); }
        var data = Data("TARVIS");
        added = ShellNotifyIcon(0, ref data);
        if (!added) { RemoveWindowSubclass(window, callback, 1); DestroyIcon(icon); throw new InvalidOperationException(); }
    }
    public static TrayIcon? TryCreate(Window window, Action open, Action<TrayConnectionAction> connection, Action<int> select, Action exit, Action<string> optionalAction, Func<string, string> optionalGlyph, Action captcha)
    {
        try { return new(window, open, connection, select, exit, optionalAction, optionalGlyph, captcha); } catch { return null; }
    }
    private NotifyData Data(string text) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyData>(), Window = window, Id = 1, Flags = 1 | 2 | 4,
        CallbackMessage = Message, Icon = currentIcon, Tip = text[..Math.Min(text.Length, 127)]
    };
    public void Update(TrayPresentation value)
    {
        if (disposed) return;
        string previousText = tooltip; nint previousIcon = currentIcon;
        presentation = value; tooltip = value.Tooltip;
        currentIcon = StatusIcon(value.Indicator);
        if (added && previousText == tooltip && previousIcon == currentIcon) return;
        var data = Data(tooltip);
        if (!ShellNotifyIcon(1, ref data)) added = ShellNotifyIcon(0, ref data);
    }
    private nint StatusIcon(TrayIndicator indicator)
    {
        if (!statusIcons.TryGetValue(indicator, out nint image))
        {
            image = TrayStatusIcon.Create(icon, Math.Max(16, GetSystemMetrics(49)), indicator);
            statusIcons[indicator] = image;
        }
        return image != 0 ? image : icon;
    }
    public bool NotifyStartup(string message, bool informational)
    {
        if (disposed || !added) return false;
        var data = Data(tooltip); data.Flags = 0x10;
        data.InfoTitle = "Автоподключение TARVIS";
        data.Info = message.Length > 255 ? message[..252] + "…" : message;
        data.InfoFlags = (informational ? 1u : 2u) | 0x80; // Honor Windows quiet-time settings.
        return ShellNotifyIcon(1, ref data);
    }
    public bool NotifyConnectionProblem(string message)
    {
        if (disposed || !added) return false;
        var data = Data(tooltip); data.Flags = 0x10;
        data.InfoTitle = "Подключение TARVIS";
        data.Info = message.Length > 255 ? message[..252] + "…" : message;
        data.InfoFlags = 2u | 0x80;
        return ShellNotifyIcon(1, ref data);
    }
    public void NotifyTraffic(string status)
    {
        if (disposed || !added || TrafficAvailability.Message(status) is not { } text) return;
        var data=Data(tooltip); data.Flags=0x10;
        data.InfoTitle=TrafficAvailability.Title(status); data.Info=text[..Math.Min(text.Length,255)];
        data.InfoFlags=TrafficAvailability.Blocked(status) ? 2u : 1u;
        ShellNotifyIcon(1,ref data);
    }
    private nint Handle(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (menuTooltip?.Handle(message, wParam, lParam) == true) return 0;
        if (TaskbarCreated != 0 && message == TaskbarCreated && !disposed)
        {
            var refreshed = Data(tooltip); added = ShellNotifyIcon(0, ref refreshed); return 0;
        }
        // Session messages belong to WindowsSessionEnd. Forward them through
        // the subclass chain so shutdown is not mistaken for a manual tray exit.
        if (message == Message && lParam == 0x203) { open(); return 0; }
        if (message == Message && lParam == 0x405) { open(); return 0; } // NIN_BALLOONUSERCLICK
        if (message == Message && lParam == 0x205)
        {
            nint menu = CreatePopupMenu();
            var images = new List<nint>();
            void MenuIcon(uint item, nint bitmap, bool byPosition = false)
            {
                if (bitmap == 0) return;
                images.Add(bitmap);
                var info = new MenuItemInfo { Size = (uint)Marshal.SizeOf<MenuItemInfo>(), Mask = 0x80, Bitmap = bitmap };
                SetMenuItemInfo(menu, item, byPosition, ref info);
            }
            try
            {
                var current = presentation;
                AppendMenu(menu, 0, 1, "Открыть TARVIS");
                SetMenuDefaultItem(menu, 1, false);
                AppendMenu(menu, 0x800, 0, "");
                var action = current?.Connection;
                AppendMenu(menu, action?.Enabled == true ? 0u : 1u, 2, MenuText(action?.Label ?? "Проверяем…"));
                var help = new Dictionary<uint, (int Position, string Text)> {
                    [2] = (2, action?.Help ?? "Дождитесь получения состояния подключения.")
                };
                if (current?.CanOpenCaptcha == true)
                {
                    AppendMenu(menu, 0, 3, "Открыть CAPTCHA");
                    help[3] = (3, "Открыть текущую CAPTCHA. После ответа подключение или проверка хешей продолжится.");
                }
                var profiles = current?.Profiles ?? [];
                if (profiles.Count > 0) AppendMenu(menu, 0x800, 0, "");
                foreach (var profile in profiles)
                {
                    string label = profile.Label + (profile.Active ? " · подключён" : "");
                    uint flags = (current?.CanSelect == true ? 0u : 1u) | (profile.Selected ? 8u : 0u);
                    AppendMenu(menu, flags, (uint)(10 + profile.Slot), MenuText(label));
                }
                AppendMenu(menu, 0x800, 0, "");
                var optional = current?.OptionalActions.Take(2).ToArray() ?? [];
                for (int index = 0; index < optional.Length; index++)
                {
                    uint actionId = (uint)(20 + index);
                    AppendMenu(menu, current?.CanOpenActions == true ? 0u : 1u, actionId, MenuText(optional[index].Label));
                    MenuIcon(actionId, TrayStatusIcon.MenuFontGlyph(optionalGlyph(optional[index].Placement), imageSize: Math.Max(16, GetSystemMetrics(49)), current?.CanOpenActions == true));
                }
                // The preceding separator already ends the last regular group.
                // An empty catalog adds neither a placeholder nor a separator,
                // including when the initial presentation is not available yet.
                if (optional.Length > 0) AppendMenu(menu, 0x800, 0, "");
                AppendMenu(menu, 0, 4, "Выход из приложения");
                int imageSize = Math.Max(16, GetSystemMetrics(49));
                MenuIcon(1, TrayStatusIcon.MenuGlyph(TrayMenuSymbol.Open, imageSize));
                MenuIcon(2, action?.Intent == TrayConnectionIntent.Cancel
                    ? TrayStatusIcon.MenuFontGlyph("\uE711", imageSize, action.Enabled)
                    : action?.Label == "Повторить подключение" ? TrayStatusIcon.MenuFontGlyph("\uE72C", imageSize, action.Enabled)
                    : TrayStatusIcon.MenuGlyph(action?.Intent == TrayConnectionIntent.Connect ? TrayMenuSymbol.Connect : TrayMenuSymbol.Stop, imageSize, action?.Enabled == true));
                if (current?.CanOpenCaptcha == true) MenuIcon(3, TrayStatusIcon.MenuFontGlyph("\uE8A7", imageSize, true));
                MenuIcon(4, TrayStatusIcon.MenuGlyph(TrayMenuSymbol.Exit, imageSize));
                GetCursorPos(out Point position); SetForegroundWindow(window);
                menuTooltip = TrayMenuTooltip.TryCreate(window, menu, help);
                uint command = TrackPopupMenu(menu, 0x100 | 2, position.X, position.Y, 0, window, 0);
                PostMessage(window, 0, 0, 0); // Finish native popup dismissal before handling the action.
                switch (command)
                {
                    case 1: open(); break;
                    case 2 when action?.CanExecute(presentation?.Connection) == true: connection(action); break;
                    case 3 when presentation?.CanOpenCaptcha == true: captcha(); break;
                    case 4: exit(); break;
                    case >= 10 and <= 12 when presentation?.CanSelect == true: select((int)command - 10); break;
                    case >= 20 and <= 21 when presentation?.CanOpenActions == true:
                        int index = (int)command - 20;
                        if (index < optional.Length) optionalAction(optional[index].Placement);
                        break;
                }
            }
            finally { menuTooltip?.Dispose(); menuTooltip = null; DestroyMenu(menu); foreach (nint image in images) TrayStatusIcon.ReleaseBitmap(image); }
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        menuTooltip?.Dispose(); menuTooltip = null;
        if (added) { var data = Data(""); ShellNotifyIcon(2, ref data); }
        RemoveWindowSubclass(window, callback, 1);
        foreach (nint statusIcon in statusIcons.Values) if (statusIcon != 0) DestroyIcon(statusIcon);
        statusIcons.Clear(); DestroyIcon(icon); added = false;
    }
    private static string MenuText(string text) => new string(text.Where(c => !char.IsControl(c)).Take(100).ToArray()).Replace("&", "&&");
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct NotifyData
    {
        public uint Size; public nint Window; public uint Id, Flags, CallbackMessage; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MenuItemInfo
    {
        public uint Size, Mask, Type, State, Id; public nint Submenu, Checked, Unchecked; public nuint Data;
        public nint Text; public uint Length; public nint Bitmap;
    }
    [DllImport("user32.dll", EntryPoint = "SetMenuItemInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetMenuItemInfo(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition, ref MenuItemInfo info);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    private delegate nint Subclass(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(nint hwnd, Subclass proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(nint hwnd, Subclass proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellNotifyIcon(uint message, ref NotifyData data);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetMenuDefaultItem(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
}

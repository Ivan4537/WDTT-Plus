using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tarvis.Core;
using Windows.System;

namespace Tarvis.App;

internal sealed class HoldToConfirmButton : StackPanel, IDisposable
{
    private readonly Button button;
    private readonly TextBlock label = new() { TextWrapping = TextWrapping.NoWrap };
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, Height = 4 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly HoldConfirmation hold = new();
    private readonly Func<bool> validate;
    private readonly Action confirm;
    private readonly Window owner;
    private readonly nint handle;
    private readonly string action;
    private Pointer? pointer;
    private int physicalKey;
    private Windows.Foundation.Rect mouseBounds;
    private Windows.Foundation.Point rootPosition;
    private NativeRect windowBounds;
    private double pointerScale;
    private bool mouseBoundsReady;
    private bool pressed, disposed;

    public HoldToConfirmButton(Window window, string action, Func<bool> validate, Action confirm)
    {
        owner = window; handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        this.action = action; this.validate = validate; this.confirm = confirm;
        Spacing = 6;
        button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        Children.Add(button); Children.Add(progress);
        ToolTipService.SetToolTip(button, "Удерживайте кнопку мышью или клавишей пробела три секунды. Отпускание отменяет подтверждение.");
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
            pointer = e.Pointer;
            physicalKey = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse ? 1 : 0;
            if (!button.CapturePointer(e.Pointer)) { Cancel(); return; }
            if (physicalKey == 1 && !CaptureMouseBounds(e)) { Cancel(); return; }
            Begin();
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Cancel()), true);
        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!pressed || pointer == null || pointer.PointerId != e.Pointer.PointerId) return;
            var point = e.GetCurrentPoint(button).Position;
            if (point.X < 0 || point.Y < 0 || point.X >= button.ActualWidth || point.Y >= button.ActualHeight) Cancel();
        }), true);
        button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Cancel()), true);
        button.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => Cancel()), true);
        button.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => Cancel()), true);
        button.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key is not (VirtualKey.Space or VirtualKey.Enter)) return;
            e.Handled = true; if (pressed) return; physicalKey = (int)e.Key; Begin();
        }), true);
        button.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        { if (e.Key is VirtualKey.Space or VirtualKey.Enter) { e.Handled = true; Cancel(); } }), true);
        button.LostFocus += (_, _) => Cancel(); Unloaded += (_, _) => Cancel();
        owner.Activated += ActivationChanged;
        timer.Tick += (_, _) => Tick(); ResetLabel();
    }
    private void Begin()
    {
        if (disposed || pressed || !validate()) { Cancel(); return; }
        pressed = true; hold.Update(true, true, Environment.TickCount64); timer.Start(); Tick();
    }
    private void Tick()
    {
        bool ready = !disposed && IsLoaded && button.IsEnabled && GetForegroundWindow() == handle &&
            (physicalKey == 0 || (GetAsyncKeyState(physicalKey) & 0x8000) != 0) &&
            (physicalKey != 1 || MouseInsideButton());
        if (!ready || !pressed) { Cancel(); return; }
        bool complete = hold.Update(true, true, Environment.TickCount64);
        progress.Value = hold.Progress;
        label.Text = complete ? "Подтверждено" : $"{action} · {hold.SecondsRemaining} с";
        if (complete) { pressed = false; timer.Stop(); confirm(); }
    }
    private void ActivationChanged(object sender, WindowActivatedEventArgs args)
    { if (args.WindowActivationState == WindowActivationState.Deactivated) Cancel(); }
    private void ResetLabel() { label.Text = action + " · удерживайте 3 с"; progress.Value = 0; }
    public void Cancel()
    {
        pressed = false; timer.Stop(); hold.Reset(); mouseBoundsReady = false;
        if (pointer != null) { var old = pointer; pointer = null; button.ReleasePointerCapture(old); }
        ResetLabel();
    }
    public void Dispose() { if (disposed) return; disposed = true; Cancel(); owner.Activated -= ActivationChanged; }
    private bool CaptureMouseBounds(PointerRoutedEventArgs args)
    {
        // Calibrate physical coordinates from the actual press. Popup automation
        // peers can expose an empty rectangle while the button is visible.
        if (!GetPhysicalCursorPos(out var cursor) || !GetWindowRect(handle, out windowBounds)) return false;
        var point = args.GetCurrentPoint(button).Position;
        pointerScale = button.XamlRoot?.RasterizationScale ?? 0;
        if (pointerScale <= 0 || point.X < 0 || point.Y < 0 ||
            point.X >= button.ActualWidth || point.Y >= button.ActualHeight) return false;
        rootPosition = button.TransformToVisual(null).TransformPoint(new(0, 0));
        mouseBounds = new(cursor.X - point.X * pointerScale, cursor.Y - point.Y * pointerScale,
            button.ActualWidth * pointerScale, button.ActualHeight * pointerScale);
        return mouseBoundsReady = true;
    }
    private bool MouseInsideButton()
    {
        // Capture can suppress popup exit events. Check the physical cursor every
        // tick and invalidate the anchor if the window, layout or DPI changes.
        if (!mouseBoundsReady || !GetPhysicalCursorPos(out var cursor) ||
            !GetWindowRect(handle, out var currentWindow) || !windowBounds.Equals(currentWindow)) return false;
        var position = button.TransformToVisual(null).TransformPoint(new(0, 0));
        return button.XamlRoot?.RasterizationScale == pointerScale &&
            Math.Abs(position.X - rootPosition.X) < 0.5 && Math.Abs(position.Y - rootPosition.Y) < 0.5 &&
            Math.Abs(button.ActualWidth * pointerScale - mouseBounds.Width) < 0.5 &&
            Math.Abs(button.ActualHeight * pointerScale - mouseBounds.Height) < 0.5 &&
            cursor.X >= mouseBounds.X && cursor.Y >= mouseBounds.Y &&
            cursor.X < mouseBounds.Right && cursor.Y < mouseBounds.Bottom;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetPhysicalCursorPos(out Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}

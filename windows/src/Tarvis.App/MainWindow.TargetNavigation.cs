using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private long navigationScrollRequest;

    // Page changes and targeted links share one cancellation sequence. A queued
    // page reset or an older asynchronous action must not scroll a newer page.
    private async Task RevealTargetAsync(FrameworkElement? target, bool focus = false)
    {
        long request = ++navigationScrollRequest;
        string section = currentSection;
        int slot = profiles.SelectedSlot;
        if (target == null) return;
        RevealField(body, target);
        double previous = double.NaN;
        for (int frame = 0; frame < 8; frame++)
        {
            await NextNavigationFrameAsync();
            if (closing || request != navigationScrollRequest || section != currentSection || slot != profiles.SelectedSlot) return;
            body.UpdateLayout();
            if (!target.IsLoaded || target.Visibility != Visibility.Visible || target.ActualHeight <= 0) continue;
            if (focus && target is Control control) { control.Focus(FocusState.Programmatic); focus = false; }
            double top;
            try { top = target.TransformToVisual(contentScroll).TransformPoint(new()).Y + contentScroll.VerticalOffset; }
            catch (ArgumentException) { return; }
            contentScroll.ChangeView(null, Math.Clamp(top - 12, 0, contentScroll.ScrollableHeight), null, true);
            if (frame > 0 && Math.Abs(previous - top) < .5) return;
            previous = top;
        }
    }

    private static async Task NextNavigationFrameAsync()
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<object>? handler = (_, _) => rendered.TrySetResult();
        CompositionTarget.Rendering += handler;
        try { await Task.WhenAny(rendered.Task, Task.Delay(150)); }
        finally { CompositionTarget.Rendering -= handler; }
    }
}

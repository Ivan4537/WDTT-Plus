using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private static void BringExpandedSectionIntoView(Expander expander)
        => BringExpandedElementIntoView(expander, () => expander.IsExpanded);

    private static void BringExpandedElementIntoView(FrameworkElement element, Func<bool> isExpanded)
    {
        if (!element.IsLoaded) return;
        // Expanding runs before WinUI applies its expanded visual state. Run
        // immediately after that setter, before the next composition frame,
        // so scrolling and the native reveal start together (no delay/timer).
        element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            if (!element.IsLoaded || !isExpanded()) return;
            ScrollViewer? scroll = null;
            for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollViewer viewer) { scroll = viewer; break; }
            if (scroll == null || scroll.ViewportHeight <= 0) return;
            element.UpdateLayout();
            double top = element.TransformToVisual(scroll).TransformPoint(new()).Y;
            double visiblePart = Math.Min(element.ActualHeight, Math.Max(0, scroll.ViewportHeight - 24));
            double delta = top < 12 ? top - 12 : Math.Max(0, top + visiblePart + 12 - scroll.ViewportHeight);
            if (Math.Abs(delta) < 1) return;
            double target = Math.Clamp(scroll.VerticalOffset + delta, 0, scroll.ScrollableHeight);
            if (Math.Abs(target - scroll.VerticalOffset) >= 1) scroll.ChangeView(null, target, null, disableAnimation: false);
        });
    }
}

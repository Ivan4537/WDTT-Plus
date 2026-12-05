using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Animation;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<StackPanel, (FrameworkElement Card, Border Attention)> optionalAttentionTargets = [];
    private FrameworkElement? applicationInformationCard;
    private int optionalAttentionRequest;
    private Storyboard? optionalAttentionAnimation;
    private Border? activeOptionalAttention;
    private DispatcherTimer? optionalAttentionTimer;

    private FrameworkElement OptionalCard(StackPanel panel, string title, UIElement content)
    {
        var card = Card(title, "", true, content);
        var attention = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Background="{ThemeResource OptionalActionAttentionBackgroundBrush}"
              BorderThickness="2" CornerRadius="10" Opacity="0" IsHitTestVisible="False"/>
            """);
        var grid = new Grid(); grid.Children.Add(card); grid.Children.Add(attention);
        optionalAttentionTargets[panel] = (grid, attention); return grid;
    }
    private async Task OpenOptionalDetailsAsync(RemoteOptionalAction source)
    {
        string? placement = OptionalActionNavigation.Destination(source, optionalActions ?? []);
        NavigateTo("Настройки");
        int request = ++optionalAttentionRequest;
        await NextNavigationFrameAsync();
        if (closing || request != optionalAttentionRequest || currentSection != "Настройки") return;
        var target = optionalPanels.Where(x => x.Placement == placement && x.Panel.IsLoaded)
            .Select(x => optionalAttentionTargets.GetValueOrDefault(x.Panel)).FirstOrDefault(x => x.Card != null);
        FrameworkElement? element = target.Card ?? applicationInformationCard;
        if (element == null || !element.IsLoaded) return;
        await RevealTargetAsync(element);
        if (closing || request != optionalAttentionRequest || currentSection != "Настройки") return;
        bool animate = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        if (target.Attention == null) return;
        await Task.Delay(animate ? 180 : 1);
        if (closing || request != optionalAttentionRequest || currentSection != "Настройки" || !target.Attention.IsLoaded) return;
        if (!animate)
        {
            activeOptionalAttention = target.Attention; target.Attention.Opacity = 1;
            optionalAttentionTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
            optionalAttentionTimer.Tick += (_, _) => StopOptionalAttention(); optionalAttentionTimer.Start(); return;
        }
        var pulse = new DoubleAnimationUsingKeyFrames();
        pulse.KeyFrames.Add(new LinearDoubleKeyFrame { Value = 0, KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero) });
        pulse.KeyFrames.Add(new LinearDoubleKeyFrame { Value = .8, KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)) });
        pulse.KeyFrames.Add(new LinearDoubleKeyFrame { Value = 0, KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300)) });
        Storyboard.SetTarget(pulse, target.Attention); Storyboard.SetTargetProperty(pulse, "Opacity");
        var storyboard = new Storyboard(); storyboard.Children.Add(pulse);
        activeOptionalAttention = target.Attention; optionalAttentionAnimation = storyboard;
        storyboard.Completed += (_, _) => { if (ReferenceEquals(optionalAttentionAnimation, storyboard)) StopOptionalAttention(); };
        storyboard.Begin();
    }
    private void StopOptionalAttention()
    {
        ++optionalAttentionRequest;
        optionalAttentionTimer?.Stop(); optionalAttentionTimer = null;
        optionalAttentionAnimation?.Stop(); optionalAttentionAnimation = null;
        if (activeOptionalAttention != null) activeOptionalAttention.Opacity = 0;
        activeOptionalAttention = null;
    }
}

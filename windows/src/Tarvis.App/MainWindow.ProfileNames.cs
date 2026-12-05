using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<int, ProfileChoiceView> profileChoices = [];

    private ComboBoxItem ProfileChoice(Profile profile)
    {
        var choice = new ProfileChoiceView();
        choice.Update(profile);
        profileChoices.Add(profile.Slot, choice);
        return choice.Item;
    }

    private sealed class ProfileChoiceView
    {
        internal readonly ComboBoxItem Item = new();
        private readonly Image flag = new() { Width = 22, Height = 16.5, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly TextBlock fallback = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
        private string? renderedName;

        internal ProfileChoiceView()
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAccessibilityView(flag, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            content.Children.Add(flag); content.Children.Add(fallback); content.Children.Add(name);
            Item.Content = content;
        }

        internal void Update(Profile profile)
        {
            if (renderedName == profile.Name) return;
            renderedName = profile.Name;
            // WinUI retains the selected item's content. Keep the item, panel
            // and text controls alive when a profile is renamed or imported.
            name.Text = profile.DisplayName;
            flag.Source = null; flag.Visibility = fallback.Visibility = Visibility.Collapsed;
            if (ProfileNamePresentation.Parse(profile.Name).CountryCode is { } code)
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Flags", code + ".svg");
                if (File.Exists(path)) { flag.Source = new SvgImageSource(new Uri(path)); flag.Visibility = Visibility.Visible; }
                else { fallback.Text = code.ToUpperInvariant(); fallback.Visibility = Visibility.Visible; }
            }
            AutomationProperties.SetName(Item, profile.DisplayName);
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly Button optionalFooterAction = new() { Visibility = Visibility.Collapsed };
    private readonly Button optionalConnectionFooterAction = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock optionalFooterLabel = new();
    private readonly TextBlock optionalConnectionFooterLabel = new();
    private readonly Button footerSettings = new();
    private readonly Border footerSettingsSelection = (Border)XamlReader.Load("""
        <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          Background="{ThemeResource SubtleFillColorSecondaryBrush}" CornerRadius="4" Visibility="Collapsed">
          <Border Background="{ThemeResource AccentFillColorDefaultBrush}" Width="3" Height="16"
            CornerRadius="2" HorizontalAlignment="Left" VerticalAlignment="Center"/>
        </Border>
        """);
    private readonly Border optionalFooterGroup = (Border)XamlReader.Load("""
        <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          Background="{ThemeResource OptionalActionCardBackgroundBrush}" BorderBrush="{ThemeResource OptionalActionCardBorderBrush}"
          BorderThickness="1" CornerRadius="8" Padding="3" Margin="8,4,8,8" Visibility="Collapsed"/>
        """);

    private FrameworkElement BuildNavigationFooter()
    {
        var footer = new StackPanel { Padding = new Thickness(0, 0, 0, 4) };
        var mode = BuildInterfaceModeNavigation(); mode.Margin = new Thickness(8, 0, 8, 0); footer.Children.Add(mode);
        ConfigureFooterButton(footerSettings);
        footerSettings.Content = FooterLabel("Настройки", new TextBlock { Text = "Настройки" });
        Help(footerSettings, PageDescription("Настройки"));
        footerSettings.Click += (_, _) => NavigateTo("Настройки");
        var settings = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        footerSettingsSelection.IsHitTestVisible = false;
        settings.Children.Add(footerSettingsSelection); settings.Children.Add(footerSettings); footer.Children.Add(settings);

        // A single surface shares the exact card brushes. Collapsing the group
        // removes its padding/margin as well; one available action needs one row.
        var actions = new StackPanel { Spacing = 2 };
        ConfigureFooterButton(optionalConnectionFooterAction, inCard: true); ConfigureFooterButton(optionalFooterAction, inCard: true);
        optionalConnectionFooterAction.Content = FooterLabel("Импорт и экспорт", optionalConnectionFooterLabel);
        optionalFooterAction.Content = FooterLabel("Дополнительное действие", optionalFooterLabel);
        optionalConnectionFooterAction.Click += async (_, _) => await RunAsync(() => OpenOptionalActionAsync("tunnel"), "Открыть действие сервиса");
        optionalFooterAction.Click += async (_, _) => await RunAsync(() => OpenOptionalActionAsync("about"), "Открыть действие сервиса");
        actions.Children.Add(optionalConnectionFooterAction); actions.Children.Add(optionalFooterAction);
        optionalFooterGroup.Child = actions; footer.Children.Add(optionalFooterGroup);
        return footer;
    }

    private static void ConfigureFooterButton(Button button, bool inCard = false)
    {
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.MinHeight = 36;
        // The card adds 4 DIP (border + padding). Compensate inside its rows
        // while preserving the surface inset and native button hit targets.
        button.Padding = inCard ? new Thickness(0, 8, 8, 8) : new Thickness(4, 8, 12, 8);
        button.BorderThickness = new Thickness(0); button.CornerRadius = new CornerRadius(4);
        // The entire row is one standard button, with native keyboard, focus,
        // touch and flyout behaviour. Normal rows are transparent over the group.
        button.Resources = (ResourceDictionary)XamlReader.Load("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <SolidColorBrush x:Key="ButtonBackground" Color="Transparent"/>
              <SolidColorBrush x:Key="ButtonBackgroundPointerOver" Color="{ThemeResource SubtleFillColorSecondary}"/>
              <SolidColorBrush x:Key="ButtonBackgroundPressed" Color="{ThemeResource SubtleFillColorTertiary}"/>
            </ResourceDictionary>
            """);
    }

    private static FrameworkElement FooterLabel(string icon, TextBlock label) => FooterLabel(OutlineIcon(icon), label);

    private static FrameworkElement FooterLabel(FrameworkElement icon, TextBlock label)
    {
        // Match top-level NavigationView items: icon centre at 24 DIP, text
        // at 48 DIP from the pane edge, with the same themed icon scaling.
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var iconBox = (Viewbox)XamlReader.Load("""
            <Viewbox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              Height="{ThemeResource NavigationViewItemOnLeftIconBoxHeight}"
              HorizontalAlignment="Center" VerticalAlignment="Center"/>
            """);
        iconBox.Child = icon;
        row.Children.Add(iconBox);
        label.FontSize = 14; label.VerticalAlignment = VerticalAlignment.Center;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 1); row.Children.Add(label);
        return row;
    }

    private void RefreshFooterSelection()
    {
        bool selected = currentSection == "Настройки";
        footerSettingsSelection.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(footerSettings, selected ? "Текущий раздел" : "");
    }
}

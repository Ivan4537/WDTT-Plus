using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private static void ConfigureTableList(ListView list)
    {
        list.Padding = new Thickness(0, 0, 16, 0);
        list.ItemContainerStyle = (Style)XamlReader.Load("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListViewItem">
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
              <Setter Property="Padding" Value="0"/>
              <Setter Property="Margin" Value="0,0,0,4"/>
            </Style>
            """);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
    }
    private static FrameworkElement TableView(ListView list, double width, params (string Label, double Width)[] columns)
    {
        var header = new Grid { ColumnSpacing = 16, Padding = new Thickness(12, 10, 28, 10) };
        for (int i = 0; i < columns.Length; i++)
        {
            header.ColumnDefinitions.Add(new() { Width = columns[i].Width < 0 ? new(1, GridUnitType.Star) : new(columns[i].Width) });
            var label = new TextBlock { Text = columns[i].Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .75, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(label, i); header.Children.Add(label);
        }
        var content = new StackPanel { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(header); content.Children.Add(list);
        return TableScroll(content);
    }
    private static ScrollViewer TableScroll(FrameworkElement content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private static void SelectContextRow(ListView list, object source)
    {
        for (var node = source as DependencyObject; node != null && node != list; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (node is ListViewItem item)
            { list.SelectedIndex = list.IndexFromContainer(item); return; }
        list.SelectedIndex = -1;
    }
}

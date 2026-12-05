using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private static StackPanel CachedActionContent(CachedRemoteAction action, Redactor clean)
    {
        var panel = new StackPanel { Spacing = 16 };
        void add(string raw, bool heading = false, bool numbered = false)
        {
            foreach (string block in PresentationText.Blocks(clean.CleanPresentation(raw), numbered))
            {
                var step = numbered ? System.Text.RegularExpressions.Regex.Match(block, @"\A([1-9]|1[0-9]|20)[.)]\s+(.+)\z") : null;
                if (step?.Success == true)
                {
                    var row = new Grid { ColumnSpacing = 12 };
                    row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                    var badge = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleFillColorSecondaryBrush}' CornerRadius='13' Width='26' Height='26' VerticalAlignment='Top'/>");
                    badge.Child = new TextBlock { Text = step.Groups[1].Value, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
                    var text = Paragraph(step.Groups[2].Value); Grid.SetColumn(text, 1);
                    row.Children.Add(badge); row.Children.Add(text); panel.Children.Add(row);
                }
                else
                {
                    var text = Paragraph(block);
                    if (heading) text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    panel.Children.Add(text);
                }
            }
        }
        add(action.Message); add(action.HelpTitle, heading: true); add(action.HelpIntro); add(action.HelpSteps, numbered: true);
        var clipboard = Paragraph("Данные будут помещены в буфер обмена без истории и облачной синхронизации, затем откроется выданная страница.");
        clipboard.FontSize = 12; clipboard.Opacity = .75; panel.Children.Add(clipboard);
        return panel;
    }
}

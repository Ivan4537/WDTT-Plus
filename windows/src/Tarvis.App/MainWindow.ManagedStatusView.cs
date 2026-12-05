using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private void RefreshManagedStatusContent(Profile profile, RemoteAccessStatus? status)
    {
        managedStatus.Children.Clear();
        void Text(string value, double size = 14, bool strong = false, bool subdued = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            foreach (string block in PresentationText.Blocks(value))
            {
                var text = Paragraph(block); text.FontSize = size;
                if (strong) text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                if (subdued) text.Opacity = .7;
                managedStatus.Children.Add(text);
            }
        }
        if (status == null)
        {
            Text(profile.LastAllowConnect == false ? "Подключение недоступно" : "Проверьте доступ к профилю", 20, strong: true);
            Text(profile.LastAllowConnect == false
                ? "Нажмите «Проверить доступ», чтобы узнать причину и увидеть доступные действия."
                : "Сервис сообщит состояние доступа и срок действия профиля.");
        }
        else
        {
            var view = ManagedAccessPresentation.Create(profile, status);
            Text(view.Title, 20, strong: true);
            Text(view.Message);
            if (view.DetailValue.Length > 0)
            {
                var detail = new StackPanel { Spacing = 3, Margin = new Thickness(0, 2, 0, 2) };
                if (view.DetailLabel.Length > 0) { var label = Paragraph(view.DetailLabel); label.FontSize = 12; label.Opacity = .7; detail.Children.Add(label); }
                var value = Paragraph(view.DetailValue); value.FontSize = 16; value.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                detail.Children.Add(value); managedStatus.Children.Add(detail);
            }
            else Text(view.Detail);
        }
        if (managedStatusErrors.TryGetValue(profile.Binding, out var error))
            Text(error, 12, subdued: true);
        if (profile.AccessCheckedAt > 0)
        {
            string last = DateTimeOffset.FromUnixTimeSeconds(profile.AccessCheckedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            Text((managedStatusErrors.ContainsKey(profile.Binding) ? "Последние полученные сведения · " : "Проверено · ") + last, 12, subdued: true);
        }
        else if (status != null) Text("Сведения получены при добавлении профиля", 12, subdued: true);
    }

    private static StackPanel ManagedActionContent(Profile profile, string message, string? consequence = null)
    {
        var panel = new StackPanel { Spacing = 12 };
        var name = Paragraph("Профиль «" + profile.DisplayName + "»"); name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        panel.Children.Add(name);
        var clean = ManagedProfiles.Redaction(profile);
        foreach (string block in PresentationText.Blocks(clean.CleanPresentation(message))) panel.Children.Add(Paragraph(block));
        if (!string.IsNullOrWhiteSpace(consequence))
        { var help = Paragraph(consequence); help.FontSize = 12; help.Opacity = .75; panel.Children.Add(help); }
        return panel;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Protocol;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    // Один request_id на значение и токен в пределах окна, включая повтор после
    // потери ответа. Повтор не становится новым действием на сервере.
    private readonly Dictionary<(string Token, string Value), Guid> formRequests = [];
    private async Task OpenActionFormAsync(RemoteOptionalAction action, RemoteActionForm form)
    {
        var panel = new StackPanel { Spacing = 12 };
        foreach (string block in PresentationText.Blocks(form.Message)) panel.Children.Add(Paragraph(block));
        var field = new TextBox { Header = form.InputLabel + (form.InputSuffix.Length > 0 ? " (" + form.InputSuffix + ")" : ""), Text = form.InitialValue, MaxLength = form.MaxCharacters };
        Help(field, form.SupportingText);
        var feedback = new InfoBar { Severity = InfoBarSeverity.Warning, IsOpen = false, IsClosable = false };
        var presets = new StackPanel { Spacing = 8 }; var buttons = new List<Button>();
        panel.Children.Add(presets);
        panel.Children.Add(field);
        if (!string.IsNullOrWhiteSpace(form.SupportingText))
        { var help = Paragraph(form.SupportingText); help.FontSize = 12; help.Opacity = .75; panel.Children.Add(help); }
        panel.Children.Add(feedback);
        var fallback = new HyperlinkButton { Content = form.FallbackLabel, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        Help(fallback, action.Message); panel.Children.Add(fallback);
        var dialog = Dialog(form.Title, panel, form.SubmitLabel.Replace("{value}", field.Text), preferredWidth: 520);
        bool pending = false, closed = false; RemoteLaunch? target = null;
        void UpdateLabel() => dialog.PrimaryButtonText = pending ? form.BusyLabel : form.SubmitLabel.Replace("{value}", field.Text);
        field.TextChanged += (_, _) => { if (!pending) { UpdateLabel(); feedback.IsOpen = false; } };
        async Task SubmitAsync(string value)
        {
            if (pending || closed) return;
            if (!form.ValidValue(value)) { feedback.Message = form.InvalidText; feedback.IsOpen = true; return; }
            pending = true; field.Text = value; UpdateLabel(); feedback.IsOpen = false;
            field.IsEnabled = fallback.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            foreach (var button in buttons) button.IsEnabled = false;
            try
            {
                var key = (form.Token, value);
                if (!formRequests.TryGetValue(key, out var request))
                {
                    if (formRequests.Count >= 64) throw new InvalidOperationException();
                    formRequests[key] = request = Guid.NewGuid();
                }
                target = await remoteGateway.ExecuteFormAsync(form, request, value);
                if (!closed && !closing) dialog.Hide();
            }
            catch (Tarvis.Core.ProfileEditException error) { if (!closed) { feedback.Message = error.Message; feedback.IsOpen = true; } }
            catch { if (!closed) { feedback.Message = form.FailureMessage; feedback.IsOpen = true; } }
            finally
            {
                pending = false;
                if (!closed)
                {
                    field.IsEnabled = fallback.IsEnabled = dialog.IsPrimaryButtonEnabled = true;
                    foreach (var button in buttons) button.IsEnabled = true;
                    UpdateLabel();
                }
            }
        }
        foreach (var choice in form.Choices)
        {
            var button = new Button { Content = new TextBlock { Text = choice.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(button, choice.Label); Help(button, form.Message);
            button.Click += async (_, _) => await SubmitAsync(choice.Value); buttons.Add(button);
        }
        for (int i = 0; i < buttons.Count; i += 2)
            presets.Children.Add(i + 1 < buttons.Count ? FormColumns(buttons[i], buttons[i + 1]) : buttons[i]);
        dialog.PrimaryButtonClick += async (_, args) => { args.Cancel = true; var deferral = args.GetDeferral(); try { await SubmitAsync(field.Text); } finally { deferral.Complete(); } };
        dialog.CloseButtonClick += (_, args) => args.Cancel = pending;
        dialog.Closed += (_, _) => closed = true;
        fallback.Click += (_, _) => { if (!pending) { target = new() { Url = action.Url, Fallback = action.Fallback }; dialog.Hide(); } };
        await dialog.ShowAsync();
        if (target != null && !closing && AppWindow.IsVisible && !await OpenManagedLaunchAsync(target))
            throw new Tarvis.Core.ProfileEditException("Ссылка получена, но браузер не открылся. Проверьте приложение для HTTPS-ссылок в Windows.");
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private sealed class BrowserProgressView
    {
        public Border Card { get; }
        private readonly TextBlock status = Paragraph("");
        private readonly TextBlock count = (TextBlock)XamlReader.Load("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource AccentTextFillColorPrimaryBrush}'/>");
        private readonly TextBlock phase = Paragraph("");
        private readonly TextBlock hint = Paragraph("");
        private readonly TextBlock subtitle = Paragraph("Четыре ссылки создаются по очереди");
        private readonly StackPanel content = new() { Spacing = 18 };
        private readonly ProgressRing activity = new() { Width = 20, Height = 20, IsActive = true };
        private readonly FontIcon stopped = (FontIcon)XamlReader.Load("<FontIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Glyph='&#xE7BA;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='20' Foreground='{ThemeResource SystemFillColorCriticalBrush}' Visibility='Collapsed'/>");
        private readonly ProgressBar[] segments = new ProgressBar[4];
        private readonly TextBlock[] labels = new TextBlock[4];
        private string message = "", phaseText = "Подготовка";
        private int completed, active;
        private bool busy = true, challenge, failed, locked, compact;

        public BrowserProgressView()
        {
            Card = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}' BorderThickness='1' CornerRadius='12' Padding='20' MaxWidth='560' HorizontalAlignment='Stretch'/>");
            Card.Name = "HashProgressCard"; Card.VerticalAlignment = VerticalAlignment.Center;
            var heading = new Grid { ColumnSpacing = 12 };
            heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            heading.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            heading.Children.Add(IconTile("Профиль владельца"));
            var headingText = new StackPanel { Spacing = 4 };
            var title = Paragraph("Получение ВК-хешей"); title.FontSize = 20; title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            subtitle.Opacity = .7; subtitle.FontSize = 13;
            headingText.Children.Add(title); headingText.Children.Add(subtitle);
            Grid.SetColumn(headingText, 1); heading.Children.Add(headingText); content.Children.Add(heading);
            var sequence = new Grid { ColumnSpacing = 8 };
            for (int i = 0; i < 4; i++)
            {
                sequence.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                var item = new StackPanel { Spacing = 6 };
                segments[i] = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6 };
                labels[i] = Paragraph("Хеш " + (i + 1)); labels[i].FontSize = 12;
                item.Children.Add(segments[i]); item.Children.Add(labels[i]);
                Grid.SetColumn(item, i); sequence.Children.Add(item);
            }
            content.Children.Add(sequence);
            var summary = new Grid { ColumnSpacing = 12 };
            summary.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            phase.FontSize = 13; phase.Opacity = .7;
            count.Name = "HashProgressCount"; count.FontSize = 24; count.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            Grid.SetColumn(count, 1); summary.Children.Add(phase); summary.Children.Add(count); content.Children.Add(summary);
            var current = new Grid { ColumnSpacing = 10 };
            current.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            current.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            activity.VerticalAlignment = VerticalAlignment.Top; activity.Margin = new(0, 2, 0, 0);
            status.FontSize = 16; status.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
            var indicator = new Grid { Width = 20, VerticalAlignment = VerticalAlignment.Top };
            indicator.Children.Add(activity); indicator.Children.Add(stopped);
            Grid.SetColumn(status, 1); current.Children.Add(indicator); current.Children.Add(status); content.Children.Add(current);
            hint.FontSize = 13; hint.Opacity = .7; content.Children.Add(hint);
            Card.Child = content;
            Reset("Подготавливаем вход в ВК…");
        }

        public void Reset(string text)
        {
            completed = active = 0; failed = challenge = locked = false; phaseText = "Подготовка";
            Message(text, true);
        }
        public void Message(string text, bool loading) { message = text; busy = loading; Refresh(); }
        public void Captcha(bool pending) { challenge = pending; Refresh(); }
        public void Fit(double availableHeight)
        {
            compact = availableHeight < 300;
            Card.Padding = new Thickness(compact ? 12 : 20);
            content.Spacing = compact ? 12 : 18;
            subtitle.Visibility = hint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }
        public void Stop(string text, bool started)
        {
            failed = true; locked = started;
            Message(started && completed == 4 ? "Хеши получены, но сохранение не завершено. Закройте окно и нажмите «Проверить готовность» в профиле." : text, false);
        }
        public void Stage(string value)
        {
            if (failed) return;
            var match = System.Text.RegularExpressions.Regex.Match(value, "\\A(PERMIT_WAIT|CALL_SENT|CALL_HASH)_([1-4])\\z");
            if (match.Success)
            {
                int number = int.Parse(match.Groups[2].Value);
                if (match.Groups[1].Value == "CALL_HASH")
                {
                    if (number <= completed) return;
                    completed = Math.Max(completed, number); active = 0;
                    phaseText = completed == 4 ? "Получение завершено" : "Получение";
                    Message(completed == 4 ? "Все четыре хеша получены. Подготавливаем сохранение…" : $"Получено ВК-хешей: {completed} из 4. Подготавливаем следующий…", true);
                }
                else if (number > completed)
                {
                    active = number; phaseText = "Получение";
                    Message(match.Groups[1].Value == "PERMIT_WAIT" ? $"Подготавливаем ВК-хеш {number} из 4…" : $"Получаем ВК-хеш {number} из 4…", true);
                }
                return;
            }
            string text = value switch
            {
                "INIT_WAIT" => "Подключаемся к ВК…",
                "SESSION_WAIT" => "Проверяем сохранённый вход в ВК…",
                "PROFILE_WAIT" or "ACCOUNT_WAIT" => "Подготавливаем подтверждение аккаунта…",
                "ACCOUNT_READY" => "Аккаунт подтверждён. Подготавливаем получение…",
                "AUTH_REQUEST" => "Ожидаем разрешение ВК. При необходимости откроется окно подтверждения.",
                "AUTH_READY" => "Доступ подтверждён. Подготавливаем получение…",
                "CLAIM_WAIT" or "CLAIM_READY" or "AUTO_READY" => "Подготавливаем первую ссылку ВК Звонков…",
                "DELIVER_WAIT" => "Сохраняем полученные хеши в выбранном VPN-профиле…",
                "DELIVER_FAILED" => "Хеши получены, но передача результата не завершена. Повторите только сохранение на странице ВК.",
                _ => ""
            };
            if (completed > 0 && !value.StartsWith("DELIVER_", StringComparison.Ordinal)) return;
            if (text.Length == 0) return;
            phaseText = value.StartsWith("DELIVER_", StringComparison.Ordinal) ? "Сохранение" : value == "AUTH_REQUEST" ? "Разрешение ВК" : completed > 0 ? "Получение" : "Подготовка";
            Message(text, value != "DELIVER_FAILED");
        }
        private void Refresh()
        {
            phase.Text = failed ? completed == 4 ? "Сохранение прервано" : "Получение остановлено" : challenge ? "Проверка CAPTCHA" : phaseText;
            status.Text = challenge && !failed ? "ВК проверяет CAPTCHA. При необходимости появится ручная проверка." : message;
            count.Text = $"{completed} / 4";
            AutomationProperties.SetName(count, $"Получено {completed} из 4 ВК-хешей");
            hint.Text = failed ? locked ? "Проверьте готовность в профиле: уже начатое получение не запускается заново." : "Можно выбрать резервный способ входа кнопкой ниже." :
                completed == 4 ? "Дождитесь сохранения. Повторно получать хеши не нужно." : "После получения приложение сохранит результат только в этом VPN-профиле.";
            activity.IsActive = busy && !failed && !challenge;
            activity.Visibility = activity.IsActive ? Visibility.Visible : Visibility.Collapsed;
            stopped.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < 4; i++)
            {
                segments[i].Value = i < completed ? 1 : 0;
                segments[i].IsIndeterminate = i + 1 == active && i >= completed && busy && !failed && !challenge;
                labels[i].Opacity = i < completed || i + 1 == active ? 1 : .55;
                labels[i].FontWeight = i < completed || i + 1 == active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }
        }
    }
}

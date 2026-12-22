using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox applicationMode = new() { Header = "Маршрутизация приложений", ItemsSource = new[] {
        "Не разделять по приложениям", "Выбранные приложения обходят VPN", "Через VPN только выбранные приложения" }, SelectedIndex = 0 };
    private readonly ListView applicationPaths = new() { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
    private readonly List<string> routedApplications = [];
    private readonly TextBox applicationSearch = new() { PlaceholderText = "Название или путь", Header = "Поиск приложений", MaxLength = 260 };
    private readonly TextBlock applicationSearchCount = Paragraph("");
    private Expander? applicationListSection;
    private string? SelectedApplicationPath => (applicationPaths.SelectedItem as FrameworkElement)?.Tag as string;
    private ContentControl? applicationRulesPanel;
    private Button? removeRoutedApplicationButton;
    private FrameworkElement ApplicationRoutingView()
    {
        var rules = new StackPanel { Spacing = 10 };
        applicationListSection = Details("Список приложений", applicationSearch, applicationSearchCount, applicationPaths);
        applicationListSection.IsExpanded = routedApplications.Count <= 8;
        rules.Children.Add(applicationListSection);
        ScrollViewer.SetVerticalScrollBarVisibility(applicationPaths, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(applicationPaths, ScrollBarVisibility.Disabled);
        ScrollViewer.SetIsVerticalScrollChainingEnabled(applicationPaths, false);
        applicationSearch.TextChanged += (_, _) => RefreshApplicationPaths();
        removeRoutedApplicationButton = Button("Убрать выбранное", RemoveRoutedApplicationAsync);
        removeRoutedApplicationButton.IsEnabled = false;
        applicationPaths.SelectionChanged += (_, _) => RefreshApplicationRouting();
        applicationPaths.RightTapped += (_, e) => SelectContextRow(applicationPaths, e.OriginalSource);
        var menu = new MenuFlyout();
        var copyPath = MenuAction("Копировать путь", () =>
        {
            if (SelectedApplicationPath is { } path) CopySensitive(path, notice);
            return Task.CompletedTask;
        });
        var removePath = MenuAction("Убрать приложение", RemoveRoutedApplicationAsync);
        menu.Items.Add(copyPath); menu.Items.Add(removePath);
        menu.Opening += (_, _) =>
        {
            bool selected = !busy && SelectedApplicationPath != null;
            copyPath.IsEnabled = selected; removePath.IsEnabled = selected && applicationMode.SelectedIndex > 0;
        };
        applicationPaths.ContextFlyout = menu;
        rules.Children.Add(ActionButtons(Button("Добавить приложение", AddRoutedApplicationAsync),
            removeRoutedApplicationButton));
        applicationRulesPanel = new ContentControl { Content = rules, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false, IsEnabled = applicationMode.SelectedIndex > 0 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(applicationMode); panel.Children.Add(applicationRulesPanel);
        panel.Children.Add(Paragraph("Выберите файлы .exe. Правила действуют в системном VPN после переподключения. Приложение с несколькими исполняемыми файлами может требовать добавления каждого из них."));
        panel.Children.Add(Paragraph("Если программа использует локальный прокси, добавьте его .exe в тот же список: маршрут выбирается для программы, которая открывает внешнее соединение."));
        panel.Children.Add(Paragraph("Оба списка работают вместе: трафик идёт через VPN, если его разрешают и правила адресов, и правила приложений. Исключение в любом списке отправляет соединение напрямую. Системные службы, системный DNS и неопределённый трафик остаются в VPN; IPv6 заблокирован. Приложения могут потребовать перезапуска после подключения."));
        panel.Children.Add(Paragraph("Неиспользуемые списки сохраняются в профиле. Чтобы снова применить список, выберите соответствующий режим."));
        Help(applicationMode, "Разделение IPv4 TCP/UDP по полному пути .exe. Неизвестный владелец соединения остаётся в VPN. IPv6 заблокирован; системный DNS защищён VPN.");
        RefreshApplicationRouting();
        return panel;
    }
    private async Task AddRoutedApplicationAsync()
    {
        var picker = OpenPicker("ApplicationRouting"); picker.FileTypeFilter.Add(".exe");
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync());
        if (file == null) return;
        if (routedApplications.Contains(file.Path, StringComparer.OrdinalIgnoreCase)) return;
        var next = routedApplications.Append(file.Path).ToArray();
        try { RoutingRules.ValidateApplications(new() { Mode = "exclude", Paths = next }); }
        catch (ArgumentException) { throw new ProfileEditException("Выберите локальный .exe. Допускается до 32 приложений; суммарная длина путей — до 6000 байт.", "profile_routing"); }
        routedApplications.Add(file.Path); applicationSearch.Text = ""; RefreshApplicationPaths(); if (applicationListSection != null) applicationListSection.IsExpanded = true; ProfileFieldsChanged();
    }
    private void RefreshApplicationPaths()
    {
        string? selected = SelectedApplicationPath;
        var visible = routedApplications.Where(path => path.Contains(applicationSearch.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        applicationPaths.ItemsSource = visible.Select(path =>
        {
            var row = new StackPanel { Tag = path, Spacing = 3, Margin = new Thickness(12, 8, 24, 8) };
            row.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            row.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, FontSize = 12, Opacity = .75 });
            Help(row, path); return row;
        }).ToArray();
        applicationPaths.SelectedItem = applicationPaths.Items.OfType<FrameworkElement>().FirstOrDefault(x => Equals(x.Tag, selected));
        if (applicationListSection != null) applicationListSection.Header = $"Список приложений · {routedApplications.Count} из 32";
        applicationSearchCount.Text = visible.Length == 0 ? "Приложения не найдены." : $"Показано: {visible.Length} из {routedApplications.Count}";
        applicationSearchCount.Visibility = applicationSearch.Text.Length > 0 || visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshApplicationRouting();
    }
    private Task RemoveRoutedApplicationAsync()
    {
        if (applicationMode.SelectedIndex > 0 && SelectedApplicationPath is { } path)
        { routedApplications.RemoveAll(value => StringComparer.OrdinalIgnoreCase.Equals(value, path)); RefreshApplicationPaths(); ProfileFieldsChanged(); }
        return Task.CompletedTask;
    }
    private void RefreshApplicationRouting()
    {
        bool enabled = applicationMode.SelectedIndex > 0;
        if (applicationRulesPanel != null) applicationRulesPanel.IsEnabled = enabled;
        if (removeRoutedApplicationButton != null)
            removeRoutedApplicationButton.IsEnabled = enabled && !busy && !closing && !exitPending &&
                SelectedApplicationPath != null;
    }
    private void LoadApplicationRouting(Profile profile)
    {
        routedApplications.Clear(); routedApplications.AddRange(profile.Routing.Applications.Paths); applicationSearch.Text = ""; RefreshApplicationPaths();
        if (applicationListSection != null) applicationListSection.IsExpanded = routedApplications.Count <= 8;
        applicationMode.SelectedIndex = profile.Routing.Applications.Mode switch { "exclude" => 1, "include" => 2, _ => 0 };
        RefreshApplicationRouting();
    }
    private ApplicationRoutingOptions ReadApplicationRouting()
    {
        if (applicationMode.SelectedIndex > 0 && routedApplications.Count == 0)
            throw new ProfileEditException("Добавьте хотя бы одно приложение или выберите «Не разделять по приложениям».");
        return new() {
            Mode = applicationMode.SelectedIndex switch { 1 => "exclude", 2 => "include", _ => "all" },
            Paths = routedApplications.ToArray()
        };
    }
}

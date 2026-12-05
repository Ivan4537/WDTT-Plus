using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private Button? headerStatus;
    private Border? headerEditBadge;
    private readonly TextBlock headerStatusText = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap, MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly FontIcon headerStatusIcon = OutlineIcon("Подключение", 15);
    private ConnectionHeaderTone? headerTone;
    private string? headerStatusHelp;
    private string? headerProfileHelp;

    private Border BuildConnectionHeader()
    {
        var shell = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource LayerFillColorDefaultBrush}' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}' BorderThickness='0,0,0,1'/>");
        var panel = new ConnectionHeaderPanel { Margin = new Thickness(20, 12, 20, 12) };
        var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var paneToggle = paneToggleButton = new Button { Content = OutlineIcon("Меню"), Width = 36, Height = 36,
            Padding = new Thickness(0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(paneToggle, "Открыть или закрыть меню");
        Help(paneToggle, "Открыть или закрыть меню разделов приложения.");
        paneToggle.Click += (_, _) => navigation.IsPaneOpen = !navigation.IsPaneOpen;
        identity.Children.Add(paneToggle);
        var logo = new Image { Width = 36, Height = 36, Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
            new Uri(Path.Combine(AppContext.BaseDirectory, "Tarvis.png"))), Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(logo, AccessibilityView.Raw);
        identity.Children.Add(logo);
        var brand = new Grid { Height = 36, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock { Text = "TARVIS", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var previousName = (TextBlock)XamlReader.Load("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Text='WDTT Plus' FontSize='9' VerticalAlignment='Center' HorizontalAlignment='Center' Foreground='{ThemeResource TextFillColorSecondaryBrush}'/>");
        previousName.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform { Y = 19 };
        brand.Children.Add(previousName);
        AutomationProperties.SetName(brand, "TARVIS, ранее WDTT Plus");
        identity.Children.Add(brand);
        panel.Children.Add(identity);

        slots.Header = null; slots.MinWidth = 170; slots.MaxWidth = 230;
        slots.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(slots, "Выбранный профиль");
        var profile = new ConnectionHeaderPanel { VerticalAlignment = VerticalAlignment.Center };
        profile.Children.Add(slots);
        headerEditBadge = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SystemFillColorCautionBackgroundBrush}' CornerRadius='6' Padding='8,5' Visibility='Collapsed' VerticalAlignment='Center'/>");
        var edits = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        edits.Children.Add(OutlineIcon("Переименовать", 13));
        editState.FontSize = 12; editState.VerticalAlignment = VerticalAlignment.Center;
        edits.Children.Add(editState); headerEditBadge.Child = edits;
        Help(headerEditBadge, "Параметры профиля изменены. Сохранить: Ctrl+S.");
        profile.Children.Add(headerEditBadge); panel.Children.Add(profile);

        var connection = new ConnectionHeaderPanel();
        var state = new Grid { ColumnSpacing = 8 };
        state.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        state.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(headerStatusText, 1);
        state.Children.Add(headerStatusIcon); state.Children.Add(headerStatusText);
        headerStatus = new Button { Content = state, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        headerStatus.Style = (Style)XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Setter Property='Background' Value='{ThemeResource SubtleFillColorSecondaryBrush}'/><Setter Property='Foreground' Value='{ThemeResource TextFillColorPrimaryBrush}'/></Style>");
        AutomationProperties.SetLiveSetting(headerStatus, AutomationLiveSetting.Polite);
        headerStatus.Click += async (_, _) =>
        {
            NavigateTo("Подключение");
            await RevealTargetAsync(vpnSharingStatus?.Visibility == Visibility.Visible ? vpnSharingStatus :
                proxySharingCard?.Visibility == Visibility.Visible ? proxySharingCard :
                connectionHero?.Visibility == Visibility.Visible ? connectionHero : gettingStarted);
        };
        connection.Children.Add(headerStatus);
        var actions = new ConnectionHeaderPanel { VerticalAlignment = VerticalAlignment.Center };
        headerDisconnect = ConnectionButton(); headerDisconnect.MinWidth = 116;
        Help(headerDisconnect, "Подключить выбранный профиль или остановить действующее подключение.");
        actions.Children.Add(headerDisconnect);
        requestCancel = new Button { Content = "Отменить запрос", Visibility = Visibility.Collapsed };
        requestCancel.Click += (_, _) => { serverCancellation?.Cancel(); managedCancellation?.Cancel(); trustedResumeCancellation?.Cancel(); if (!updateInstalling) updateCancellation?.Cancel(); activeDialog?.Hide(); };
        Help(requestCancel, "Отменить ожидание текущего запроса. Уже выполненные сервером изменения сохранятся.");
        actions.Children.Add(requestCancel);
        connection.Children.Add(actions); panel.Children.Add(connection);

        var content = new StackPanel(); content.Children.Add(panel);
        operationCaption.FontSize = 12;
        operationCaption.Margin = new Thickness(20, 0, 20, 8);
        content.Children.Add(operationCaption); content.Children.Add(operationProgress);
        shell.Child = content;
        RefreshConnectionHeader();
        return shell;
    }

    private void RefreshConnectionHeader()
    {
        if (headerStatus == null) return;
        var presentation = ConnectionHeaderPresentation.Create(snapshot, uiServiceAvailable, connectionRequestInFlight, stoppingConnection || exitPending);
        string label = !uiServiceAvailable ? LocalServiceAccess.Title(serviceAccessCode) : presentation.Label;
        if (headerStatusText.Text != label)
        {
            headerStatusText.Text = label;
            AutomationProperties.SetName(headerStatus, label + ". Открыть подключение");
        }
        string help = snapshot?.Slot is >= 0 and < 3 && ConnectionPresentation.CanStopRuntime(snapshot)
            ? $"Подключение «{profiles.Profiles[snapshot.Slot.Value].DisplayName}». Открыть подробности." : "Открыть состояние и параметры подключения.";
        if (headerStatusHelp != help) { headerStatusHelp = help; Help(headerStatus, help); }
        string profileHelp = $"Профиль «{profiles.Profiles[profiles.SelectedSlot].DisplayName}». При активном соединении выбор заполненного профиля переключает подключение.";
        if (headerProfileHelp != profileHelp) { headerProfileHelp = profileHelp; Help(slots, profileHelp); }
        if (headerTone != presentation.Tone)
        {
            headerTone = presentation.Tone;
            headerStatusIcon.Glyph = presentation.Tone switch
            {
                ConnectionHeaderTone.Ready => "\uE73E",
                ConnectionHeaderTone.Error => "\uEA39",
                ConnectionHeaderTone.Attention => "\uE7BA",
                ConnectionHeaderTone.Progress => "\uE895",
                _ => "\uE71B"
            };
        }
        if (headerEditBadge != null) headerEditBadge.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        if (headerDisconnect != null)
        {
            bool primary = !ConnectionPresentation.CanStopRuntime(snapshot) && !connectionRequestInFlight && !stoppingConnection;
            if (primary) headerDisconnect.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            else headerDisconnect.ClearValue(FrameworkElement.StyleProperty);
        }
    }
}

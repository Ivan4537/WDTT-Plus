using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Tarvis.App;

// Concealed values use PasswordBox; revealed values use the native text editor
// so selection, copy, cut and paste work normally. Multiline keys retain newlines.
internal sealed class SecretBox : UserControl
{
    private readonly PasswordBox input = new() { PasswordRevealMode = PasswordRevealMode.Hidden, Padding = new Thickness(12, 5, 44, 5) };
    private readonly ToggleButton reveal;
    private readonly TextBlock header;
    private readonly FrameworkElement slash;
    private readonly Grid layout = new();
    private TextBox? document;
    private string documentValue = "";
    private string maskedValue = "";
    private bool updating;
    public bool Multiline { get; init; }
    public bool IsReadOnly { get; init; }

    public SecretBox()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        header = (TextBlock)XamlReader.Load("""
            <TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                Margin="{ThemeResource PasswordBoxTopHeaderMargin}" TextWrapping="Wrap"
                Foreground="{ThemeResource TextControlHeaderForeground}" Visibility="Collapsed"/>
            """);
        reveal = (ToggleButton)XamlReader.Load("""
            <ToggleButton xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="32" Height="28" Padding="0" BorderThickness="0"
                Background="Transparent" HorizontalAlignment="Right" VerticalAlignment="Center"
                HorizontalContentAlignment="Center" VerticalContentAlignment="Center"
                Margin="0,2,2,2" FocusVisualMargin="-2">
              <ToggleButton.Resources>
                <SolidColorBrush x:Key="ToggleButtonBackgroundChecked" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundPointerOver" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundCheckedPointerOver" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundPressed" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundCheckedPressed" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundDisabled" Color="Transparent"/>
                <SolidColorBrush x:Key="ToggleButtonBackgroundCheckedDisabled" Color="Transparent"/>
              </ToggleButton.Resources>
            </ToggleButton>
            """);
        var eye = (Grid)XamlReader.Load("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="18" Height="18" IsHitTestVisible="False">
              <Path Data="M1,9 C3,5.5 5.5,3.5 9,3.5 C12.5,3.5 15,5.5 17,9 C15,12.5 12.5,14.5 9,14.5 C5.5,14.5 3,12.5 1,9 Z"
                    Stroke="{ThemeResource TextFillColorPrimaryBrush}" StrokeThickness="1.4" StrokeLineJoin="Round"/>
              <Ellipse Width="4.5" Height="4.5" Stroke="{ThemeResource TextFillColorPrimaryBrush}" StrokeThickness="1.4"/>
              <Path Data="M2,2 L16,16" Stroke="{ThemeResource TextFillColorPrimaryBrush}" StrokeThickness="1.4"
                    StrokeStartLineCap="Round" StrokeEndLineCap="Round" Visibility="Collapsed"/>
            </Grid>
            """);
        slash = (FrameworkElement)eye.Children[2]; reveal.Content = eye;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(layout, 1);
        root.Children.Add(header); root.Children.Add(layout);
        layout.Children.Add(input); layout.Children.Add(reveal); Content = root;
        AutomationProperties.SetLabeledBy(input, header);
        IsEnabledChanged += (_, _) => eye.Opacity = IsEnabled ? 1 : .4;
        input.PasswordChanged += (_, _) =>
        {
            if (IsReadOnly && !updating) { updating = true; try { input.Password = maskedValue; } finally { updating = false; } return; }
            if (Multiline && !updating && input.Password != maskedValue)
                documentValue = maskedValue = input.Password;
        };
        input.Paste += async (_, args) =>
        {
            if (IsReadOnly) { args.Handled = true; return; }
            if (!Multiline) return;
            args.Handled = true;
            try
            {
                var clipboard = Clipboard.GetContent();
                if (clipboard.Contains(StandardDataFormats.Text)) Password = await clipboard.GetTextAsync();
            }
            catch { ToolTipService.SetToolTip(input, "Не удалось вставить ключ. Попробуйте загрузить его из файла."); }
        };
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "Копировать значение", KeyboardAcceleratorTextOverride = "Ctrl+C" };
        copy.Click += (_, _) => CopyText(Password, input);
        var paste = new MenuFlyoutItem { Text = "Вставить", KeyboardAcceleratorTextOverride = "Ctrl+V" };
        paste.Click += (_, _) => input.PasteFromClipboard();
        var selectAll = new MenuFlyoutItem { Text = "Выделить всё", KeyboardAcceleratorTextOverride = "Ctrl+A" };
        selectAll.Click += (_, _) => input.SelectAll();
        menu.Items.Add(copy); menu.Items.Add(paste); menu.Items.Add(selectAll); input.ContextFlyout = menu;
        menu.Opening += (_, _) => { copy.IsEnabled = Password.Length > 0; paste.IsEnabled = !IsReadOnly; };
        var copyKey = new KeyboardAccelerator { Key = VirtualKey.C, Modifiers = VirtualKeyModifiers.Control, ScopeOwner = input };
        copyKey.Invoked += (_, args) => { args.Handled = true; CopyText(Password, input); };
        input.KeyboardAccelerators.Add(copyKey);
        reveal.Checked += (_, _) => RefreshReveal();
        reveal.Unchecked += (_, _) => RefreshReveal();
        Unloaded += (_, _) => Conceal();
        RefreshReveal();
    }

    public string Header
    {
        get => header.Text;
        set { header.Text = value; header.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible; RefreshReveal(); }
    }
    public string Password
    {
        get => document?.Text.ReplaceLineEndings("\n") ?? (Multiline ? documentValue : input.Password);
        set
        {
            Conceal();
            if (!Multiline) { updating = true; try { maskedValue = value; input.Password = value; } finally { updating = false; } return; }
            documentValue = value.ReplaceLineEndings("\n"); RefreshMask();
        }
    }
    public int MaxLength
    {
        get => input.MaxLength;
        set { input.MaxLength = value; if (document != null) document.MaxLength = value; }
    }
    public event RoutedEventHandler PasswordChanged
    {
        add => input.PasswordChanged += value;
        remove => input.PasswordChanged -= value;
    }
    private void Conceal() { reveal.IsChecked = false; input.PasswordRevealMode = PasswordRevealMode.Hidden; }
    private void RefreshReveal()
    {
        bool visible = reveal.IsChecked == true;
        reveal.VerticalAlignment = Multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (visible && document == null)
        {
            // WinUI editors use CR internally; SSH key parsers expect LF/CRLF.
            var editor = new TextBox { AcceptsReturn = Multiline,
                Text = (Multiline ? documentValue : input.Password).ReplaceLineEndings("\r\n"),
                TextWrapping = Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MaxLength = MaxLength, Padding = new Thickness(12, 5, 44, 5),
                IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, IsReadOnly = IsReadOnly };
            editor.Loaded += (_, _) => HideClearButton(editor);
            if (Multiline) { editor.MinHeight = 100; editor.MaxHeight = 200; }
            document = editor;
            AutomationProperties.SetLabeledBy(editor, header);
            editor.TextChanged += (_, _) =>
            {
                if (document != editor) return;
                if (Multiline) { documentValue = editor.Text.ReplaceLineEndings("\n"); RefreshMask(); }
                else input.Password = editor.Text;
            };
            editor.CopyingToClipboard += (_, args) => { args.Handled = true; CopySelection(editor); };
            editor.CuttingToClipboard += (_, args) =>
            {
                args.Handled = true;
                if (CopySelection(editor)) editor.SelectedText = "";
            };
            layout.Children.Insert(1, editor); input.Visibility = Visibility.Collapsed;
        }
        else if (!visible && document != null)
        {
            var editor = document;
            if (Multiline) { documentValue = editor.Text.ReplaceLineEndings("\n"); RefreshMask(); }
            else input.Password = editor.Text;
            document = null; editor.Text = "";
            layout.Children.Remove(editor); input.Visibility = Visibility.Visible;
        }
        input.PasswordRevealMode = PasswordRevealMode.Hidden;
        slash.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        string action = visible ? "Скрыть ввод" : "Показать ввод";
        AutomationProperties.SetName(reveal, Header.Length == 0 ? action : action + ": " + Header);
        ToolTipService.SetToolTip(reveal, action);
    }
    private static bool CopySelection(TextBox editor)
    {
        if (editor.SelectionLength == 0) return false;
        return CopyText(editor.SelectedText, editor);
    }
    private static void HideClearButton(DependencyObject parent)
    {
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: "DeleteButton" } button)
            { button.MinWidth = button.Width = button.MaxWidth = 0; button.IsHitTestVisible = false; }
            else HideClearButton(child);
        }
    }
    private static bool CopyText(string text, FrameworkElement source)
    {
        if (text.Length == 0) return false;
        try
        {
            var data = new DataPackage(); data.SetText(text);
            return Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        }
        catch { ToolTipService.SetToolTip(source, "Не удалось скопировать. Попробуйте ещё раз."); return false; }
    }
    private void RefreshMask()
    {
        updating = true;
        try { input.Password = documentValue.Replace("\r", "").Replace("\n", ""); maskedValue = input.Password; }
        finally { updating = false; }
    }
}

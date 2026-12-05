using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

[Microsoft.UI.Xaml.Data.Bindable]
public sealed class ServerBackupRow
{
    internal AdminBackupInfo Copy { get; init; } = new() { Id = "" };
    public string Id => Copy.Id;
    public string Created => AdminBackupStatus.Date(Copy.CreatedAt);
    public string Status => Copy.Valid ? "Исправна" : "Повреждена";
    public string Size => DataSize.Format(Copy.Bytes);
    public string Clients => Copy.Clients.ToString(CultureInfo.InvariantCulture);
    public string Devices => Copy.Devices.ToString(CultureInfo.InvariantCulture);
}

internal sealed partial class MainWindow
{
    private FrameworkElement? backupTable;
    private FrameworkElement BackupTableView()
    {
        if (backupTable != null) return backupTable;
        serverBackups.MaxHeight = 360;
        ConfigureTableList(serverBackups);
        serverBackups.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}" BorderThickness="0,0,0,1" Padding="12,12">
                <Grid ColumnSpacing="16">
                  <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="110"/>
                    <ColumnDefinition Width="95"/>
                    <ColumnDefinition Width="70"/>
                    <ColumnDefinition Width="90"/>
                  </Grid.ColumnDefinitions>
                  <TextBlock Text="{Binding Created}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" ToolTipService.ToolTip="{Binding Id}"/>
                  <Border Grid.Column="1" Background="{ThemeResource ControlFillColorSecondaryBrush}" CornerRadius="6" Padding="8,4" HorizontalAlignment="Left" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Status}"/>
                  </Border>
                  <TextBlock Grid.Column="2" Text="{Binding Size}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="3" Text="{Binding Clients}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="4" Text="{Binding Devices}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                </Grid>
              </Border>
            </DataTemplate>
            """);
        var scroll = TableView(serverBackups, 720, ("Создана", -1), ("Состояние", 110), ("Размер", 95), ("Клиенты", 70), ("Устройства", 90));
        serverBackups.SelectionChanged += (_, _) => RefreshUiState();
        serverBackups.RightTapped += (_, e) => SelectContextRow(serverBackups, e.OriginalSource);
        serverBackups.ContextFlyout = BackupActionsMenu(includeTableActions: true);
        serverBackups.DoubleTapped += async (_, _) =>
        {
            if (busy || serverBackups.SelectedItem is not ServerBackupRow row) return;
            await RunAsync(ShowBackupInformationAsync, "Сведения о копии");
        };
        return backupTable = scroll;
    }
    private Task ShowBackupInformationAsync()
    {
        var copy = SelectedBackup();
        var row = new ServerBackupRow { Copy = copy };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(InformationRows(("Создана", row.Created), ("Состояние", row.Status),
            ("Размер", row.Size), ("Клиентов", row.Clients), ("Устройств", row.Devices)));
        panel.Children.Add(Details("Идентификатор копии", Selectable(row.Id)));
        return ShowBackupDialogAsync(panel);
    }
    private async Task ShowBackupDialogAsync(FrameworkElement panel) => await Dialog("Резервная копия", panel, preferredWidth: 620).ShowAsync();
    private MenuFlyout BackupActionsMenu(bool includeTableActions = false)
    {
        var menu = new MenuFlyout();
        var details = MenuAction("Сведения о копии", ShowBackupInformationAsync);
        var verify = MenuAction("Проверить целостность", VerifyBackupAsync);
        var export = MenuAction("Скачать с паролем", ExportBackupAsync);
        var restore = MenuAction("Восстановить сервер", RestoreStoredBackupAsync);
        var delete = MenuAction("Удалить копию", DeleteBackupAsync);
        menu.Items.Add(details); menu.Items.Add(verify); menu.Items.Add(export); menu.Items.Add(restore);
        menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(delete);
        var rowParts = menu.Items.ToArray();
        MenuFlyoutItem[] tableActions = includeTableActions ? [MenuAction("Обновить список", RefreshBackupsAsync),
            MenuAction("Создать резервную копию", CreateBackupAsync), MenuAction("Настроить расписание", ConfigureBackupsAsync)] : [];
        var tableSeparator = new MenuFlyoutSeparator();
        if (tableActions.Length > 0) { menu.Items.Add(tableSeparator); foreach (var action in tableActions) menu.Items.Add(action); }
        menu.Opening += (_, _) =>
        {
            bool selected = !busy && backupReply != null && serverBackups.SelectedItem is ServerBackupRow row && backupReply.Copies.Any(x => x.Id == row.Id);
            foreach (var part in rowParts) part.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            tableSeparator.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            details.IsEnabled = verify.IsEnabled = selected;
            bool valid = selected && serverBackups.SelectedItem is ServerBackupRow selectedRow && selectedRow.Copy.Valid;
            export.IsEnabled = restore.IsEnabled = valid;
            delete.IsEnabled = selected && (!valid || backupReply!.Valid > 1);
            foreach (var action in tableActions) action.IsEnabled = !busy;
        };
        return menu;
    }
}

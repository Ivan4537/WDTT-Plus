using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly StackPanel journalRows = new() { Spacing = 4 };
    private readonly TextBlock journalSummary = Paragraph("");
    private readonly TextBlock journalFailures = Selectable("");
    private readonly JournalHistory journalHistory = new();
    private readonly TabView journalScopes = new() { IsAddTabButtonVisible = false, CanDragTabs = false, CanReorderTabs = false, TabWidthMode = TabViewWidthMode.SizeToContent };
    private readonly Dictionary<string, (Grid Row, TextBlock Count, TextBlock Time)> journalViews = [];
    private static readonly Guid savedJournalInstance = new("c19d3509-cd67-4528-a533-7d3bca41a8e0");
    private readonly Dictionary<long, LogEntry> journalActionDetails = [];
    private string[] journalOrder = [];
    private string lastFailureSource = "";
    private string technicalFailures = "";
    private bool updatingJournalScopes, journalScopeChosen, journalRefreshQueued;
    private int lastJournalProfile = -1;
    private int journalRenderedScope = -2;
    private Expander? journalFailureDetails;

    private void BuildJournalPage()
    {
        var scroll = new ScrollViewer { Content = journalRows, MaxHeight = 520, Padding = new Thickness(0, 0, 20, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsVerticalScrollChainingEnabled = false };
        journalFailureDetails = Details("Технические сведения о сбоях", journalFailures);
        journalScopes.SelectionChanged += (_, _) =>
        {
            if (updatingJournalScopes || !journalScopes.IsLoaded || currentSection != "Журнал" || journalScopes.SelectedItem == null) return;
            journalScopeChosen = true;
            RequestJournalRefresh();
        };
        journalScopes.Loaded += (_, _) => RequestJournalRefresh();
        AddCard("Журнал событий", "", journalScopes, logLevel,
            ActionButtons(Button("Копировать журнал", CopyLogsAsync), Button("Сохранить журнал", () => SaveReportAsync(true))), journalSummary, scroll);
        body.Children.Add(journalFailureDetails);
        Help(journalScopes, "Вкладки профилей появляются после первого события. Общие события и старые записи без номера профиля хранятся отдельно.");
        Help(journalSummary, "Повторяющиеся события объединены; число справа — количество повторений. Время показывает последнее событие. Полный порядок доступен в выгрузке.");
        RefreshLogs();
    }
    private string JournalFilter() => logLevel.SelectedIndex switch { 1 => "problems", 2 => "info", 3 => "warning", 4 => "error", _ => "all" };
    private int? JournalSlot => journalScopes.SelectedItem is TabViewItem { Tag: int slot } && slot >= 0 ? slot : null;
    private void RequestJournalRefresh()
    {
        if (journalRefreshQueued || closing) return;
        journalRefreshQueued = true;
        DispatcherQueue.TryEnqueue(() => { journalRefreshQueued = false; if (!closing) RefreshLogs(); });
    }
    private void RefreshJournalScopes()
    {
        updatingJournalScopes = true;
        try
        {
            if (journalScopes.TabItems.Count == 0) journalScopes.TabItems.Add(new TabViewItem { Header = "Общие", Tag = -1, IsClosable = false });
            for (int slot = 0; slot < 3; slot++)
            {
                var item = journalScopes.TabItems.OfType<TabViewItem>().FirstOrDefault(x => Equals(x.Tag, slot));
                if (item == null && journalHistory.HasSlot(slot))
                {
                    item = new TabViewItem { Tag = slot, IsClosable = false };
                    int position = 1 + journalScopes.TabItems.OfType<TabViewItem>().Count(x => x.Tag is int existing && existing >= 0 && existing < slot);
                    journalScopes.TabItems.Insert(position, item);
                }
                if (item != null)
                {
                    string label = $"{slot + 1} · {profiles.Profiles[slot].DisplayName}";
                    if (item.Header is not TextBlock title) item.Header = title = new TextBlock { MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis };
                    title.Text = label; Help(item, label);
                }
            }
            if (lastJournalProfile != profiles.SelectedSlot) { lastJournalProfile = profiles.SelectedSlot; journalScopeChosen = false; }
            if (!journalScopeChosen || journalScopes.SelectedItem == null)
                journalScopes.SelectedItem = journalScopes.TabItems.OfType<TabViewItem>().FirstOrDefault(x => Equals(x.Tag, profiles.SelectedSlot)) ?? journalScopes.TabItems[0];
        }
        finally { updatingJournalScopes = false; }
    }
    private void CaptureJournal()
    {
        if (snapshot != null) journalHistory.Observe(snapshot.InstanceId, snapshot.Logs);
        string source = Tarvis.Platform.FailureLog.Read();
        if (source == lastFailureSource) return;
        lastFailureSource = source;
        var saved = SavedFailureHistory.Read(source); technicalFailures = saved.Technical;
        journalHistory.Observe(savedJournalInstance, saved.Operations.Select(x => journalActionDetails.GetValueOrDefault(x.Sequence, x)));
    }
    private void RefreshLogs()
    {
        CaptureJournal();
        // TabView resets its inner collection while leaving the visual tree.
        // Never mutate it from that SelectionChanged callback or while unloaded.
        if (currentSection != "Журнал" || !journalScopes.IsLoaded) return;
        RefreshJournalScopes();
        var rows = ConnectionJournal.Compact(journalHistory.ForSlot(JournalSlot), JournalFilter());
        string[] order = rows.Select(x => x.Level + "\n" + x.Message).ToArray();
        int scope = JournalSlot ?? -1;
        if (scope != journalRenderedScope || order.Length != journalOrder.Length || !order.ToHashSet().SetEquals(journalOrder))
        {
            journalRenderedScope = scope;
            journalRows.Children.Clear(); journalViews.Clear(); journalOrder = order;
            foreach (var row in rows)
            {
                var grid = (Grid)XamlReader.Load("""
                    <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="8,9" ColumnSpacing="10">
                      <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                      <FontIcon x:Name="Severity" FontSize="15" VerticalAlignment="Top" Margin="0,3,0,0"/>
                      <StackPanel Grid.Column="1" Spacing="4">
                        <TextBlock x:Name="Message" TextWrapping="Wrap" IsTextSelectionEnabled="True"/>
                        <TextBlock x:Name="Time" FontSize="12" Opacity="0.65"/>
                      </StackPanel>
                      <Border Grid.Column="2" Background="{ThemeResource ControlFillColorSecondaryBrush}" CornerRadius="10" Padding="8,2" VerticalAlignment="Top">
                        <TextBlock x:Name="Count" FontSize="12"/>
                      </Border>
                    </Grid>
                    """);
                var text = (TextBlock)grid.FindName("Message"); text.Text = row.Message;
                var icon = (FontIcon)grid.FindName("Severity"); icon.Glyph = row.Level switch { "error" => "\uE783", "warning" => "\uE7BA", _ => "\uE946" };
                if (row.Level != "info") text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                Help(grid, row.Level switch { "error" => "Ошибка", "warning" => "Предупреждение", _ => "Информация" });
                journalRows.Children.Add(grid); journalViews.Add(row.Level + "\n" + row.Message,
                    (grid, (TextBlock)grid.FindName("Count"), (TextBlock)grid.FindName("Time")));
            }
        }
        foreach (var row in rows)
        {
            var view = journalViews[row.Level + "\n" + row.Message]; view.Count.Text = "×" + row.Count;
            view.Time.Text = JournalTime(row.Timestamp); view.Time.Visibility = row.Timestamp > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        long errors = rows.Where(x => x.Level == "error").Sum(x => x.Count), warnings = rows.Where(x => x.Level == "warning").Sum(x => x.Count);
        journalSummary.Text = rows.Count == 0 ? "Нет событий для выбранного уровня." : $"Событий: {rows.Sum(x => x.Count)} · предупреждений: {warnings} · ошибок: {errors}";
        if (journalFailures.Text != technicalFailures) journalFailures.Text = technicalFailures;
        if (journalFailureDetails != null) journalFailureDetails.Visibility = JournalSlot == null && technicalFailures.Length > 0 && JournalFilter() != "info" ? Visibility.Visible : Visibility.Collapsed;
    }
    private static string JournalTime(long timestamp) => timestamp > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp).ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) : "";
    private string JournalExport(bool includeFailures = true, int? connectionSlot = null)
    {
        CaptureJournal();
        string filter = connectionSlot != null ? "all" : JournalFilter();
        var entries = connectionSlot is int profileSlot ? journalHistory.ForConnection(profileSlot) :
            journalHistory.ForSlot(JournalSlot);
        string events = string.Join('\n', entries.Where(x => filter == "all" || filter == "problems" && x.Level is "error" or "warning" || x.Level == filter)
            .Select(x => $"{JournalTime(x.Timestamp)} [{(x.Slot is { } slot ? "Профиль " + (slot + 1) : "Общие")}] [{x.Level}] " +
                (x.Code.Length > 0 ? $"[{x.Code}] " : "") + x.Message + (x.Repeats > 1 ? $" ×{x.Repeats}" : "")));
        string failures = includeFailures && connectionSlot == null && JournalSlot == null && filter != "info" ? SupportDiagnostics.SafeFailureLog(Tarvis.Platform.FailureLog.Read()) : "";
        return "Журнал TARVIS для Windows " + ApplicationVersion + "\nСохранено: " + DateTimeOffset.Now.ToString("dd.MM.yyyy HH:mm:ss zzz") +
            "\nПовторы служебных событий объединены в пределах этапа подключения.\n\n" + events +
            (failures.Length > 0 ? "\n\nТехнические записи диагностики:\n" + failures : "");
    }
    private async Task ObserveActionAsync(Func<Task> action)
    {
        int slot = profiles.SelectedSlot; string section = currentSection, caption = currentOperation;
        var profile = profiles.Profiles[slot];
        try { await action(); }
        catch (Exception error)
        {
            string level = error switch {
                OperationCanceledException => "info", ProfileEditException or FormatException or RemoteRequestException or LocalServiceAccessException => "warning",
                Tarvis.Admin.AdminException e when e.Code == "cancelled" => "info",
                Tarvis.Admin.AdminException e when e.RequiresAccessReview => "warning", _ => "error"
            };
            string message = error switch {
                OperationCanceledException => "Действие отменено.", ProfileEditException or Tarvis.Admin.AdminException or RemoteRequestException or LocalServiceAccessException => error.Message,
                FormatException => "Файл, ссылка или пароль файла не подходят. Проверьте данные.",
                _ => LocalOperationFailure.Message(error)
            };
            message = ManagedProfiles.Redaction(profile).Clean(message);
            if (profile.Server is { } server) message = new Redactor([server.Password, server.MainPassword, server.PrivateKey, server.Passphrase]).Clean(message);
            string code = error switch {
                OperationCanceledException => "cancelled",
                LocalServiceAccessException e => e.Code,
                Tarvis.Admin.AdminException e => FailureDiagnostics.KnownCode(e.Code) ? e.Code : "server_action",
                ProfileConflictException => "profile_conflict",
                ProfileEditException e when FailureDiagnostics.KnownCode(e.Code) => e.Code,
                ProfileEditException => "profile_validation",
                RemoteRequestException => "service_request", FormatException => "invalid_document", _ => LocalOperationFailure.Code(error)
            };
            RecordActionFailure(error, JournalOperation.Capture(caption, section, slot, level), code, message);
            throw;
        }
    }
    private void RecordActionFailure(Exception error, JournalOperation operation, string code, string message)
    {
        long sequence = Tarvis.Platform.FailureLog.Record(error, FailureArea.Operation, code, operation);
        var entry = new LogEntry(sequence, operation.Level, operation.Describe(message), 1, operation.Slot,
            new DateTimeOffset(sequence, TimeSpan.Zero).ToUnixTimeMilliseconds()) { Code = code };
        journalActionDetails[sequence] = entry;
        foreach (long old in journalActionDetails.Keys.OrderDescending().Skip(400).ToArray()) journalActionDetails.Remove(old);
        journalHistory.Observe(savedJournalInstance, [entry]);
    }
    private void RecordJournalSuccess(string message, bool general = false)
    {
        journalHistory.AddAction(general ? null : profiles.SelectedSlot, "info", message);
        if (currentSection == "Журнал") RefreshLogs();
    }
}

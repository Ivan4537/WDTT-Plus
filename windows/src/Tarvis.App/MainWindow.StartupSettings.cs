using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private StartupPreferences startupPreferences = new();
    private StartupPreferencesStore? startupPreferencesStore;
    private bool startupPreferencesAvailable, loadingStartupPreferences, startupEnabled;
    private readonly ToggleSwitch startupToggle = new() { Header = "Запускать при входе в Windows", OnContent = "Включено", OffContent = "Выключено" };
    private readonly RadioButtons startupMode = new() { Header = "При автозапуске", MaxColumns = 1 };
    private readonly CheckBox startupLastSelected = new() { Content = "Использовать последний выбранный профиль" };
    private readonly ComboBox startupProfile = new() { Header = "Профиль для подключения", HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240, MaxWidth = 420 };
    private readonly TextBlock startupProblem = Paragraph("");
    private FrameworkElement? startupProfilePanel;
    private WindowsSessionEnd? sessionEndMessages;
    private readonly StartupSessionEnd sessionEndState = new();
    private readonly StartupConnectionHistory startupConnectionHistory = new();

    private void InitializeStartupPreferences(bool background)
    {
        try
        {
            startupEnabled = StartupRegistration.Enabled;
            startupPreferencesStore = UserStartupPreferences.CreateStore();
            startupPreferences = startupPreferencesStore.Load(startupEnabled);
            // A normal launch supersedes an unconsumed previous logoff receipt.
            if (!background) startupPreferences = startupPreferences with { Resume = null };
            startupPreferencesStore.Save(startupPreferences);
            startupPreferencesAvailable = true;
        }
        catch
        { notice.Text = "Не удалось прочитать настройки автозапуска. Автоподключение приостановлено; проверьте настройки приложения."; }
        try
        {
            sessionEndMessages = new(WinRT.Interop.WindowNative.GetWindowHandle(this),
                applicationOnly => sessionEndState.Query(CaptureStartupResume(), applicationOnly),
                (ending, applicationOnly) =>
                {
                    var result = sessionEndState.End(ending, applicationOnly);
                    try
                    {
                        if (result.Commit && startupPreferencesAvailable)
                        {
                            startupPreferences = startupPreferences with { Resume = result.Resume };
                            startupPreferencesStore!.Save(startupPreferences);
                        }
                    }
                    finally
                    {
                        // Manual exit and Restart Manager must not leave a
                        // restoration receipt. Only confirmed Windows session
                        // completion can preserve the receipt just captured.
                        if (ending) _ = ExitAsync(preserveStartupResume: result.Commit && !applicationOnly);
                    }
                });
        }
        catch (Exception error) { FailureLog.Record(error, FailureArea.Operation, "application_error", new("Подготовить завершение сеанса Windows", "Настройки", null, "error")); }
        Closed += (_, _) => sessionEndMessages?.Dispose();
        try
        {
            var installerExit = new InstallerExitSignal(DispatcherQueue, () => _ = ExitForInstallerAsync());
            Closed += (_, _) => installerExit.Dispose();
        }
        catch (Exception error) { FailureLog.Record(error, FailureArea.Operation, "application_error", new("Подготовить обслуживание приложения", "Настройки", null, "error")); }
    }

    private StartupResume? CaptureStartupResume()
    {
        if (!startupPreferencesAvailable || !StartupRegistration.Enabled ||
            startupPreferences.Mode != StartupConnectionMode.Restore || closing || exitPending || stoppingConnection ||
            connectionRequestInFlight || startupConnectionHistory.Resume is not { } receipt) return null;
        try
        {
            var saved = StartupPreferences.AtSlot(vault.Load(), receipt.Slot);
            if (AutomaticStartupProfile.Problem(saved).Length > 0 || AutomaticStartupProfile.Identity(saved) != receipt.Identity) return null;
            return receipt;
        }
        catch { return null; }
    }

    private void ObserveStartupConnection(Tarvis.Protocol.ServiceSnapshot value)
    {
        startupConnectionHistory.Observe(value, slot =>
        {
            try
            {
                var saved = StartupPreferences.AtSlot(vault.Load(), slot);
                if (AutomaticStartupProfile.Problem(saved).Length > 0 || saved.Profiles[slot].Mode != value.Mode) return null;
                return new(slot, AutomaticStartupProfile.Identity(saved), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            catch { return null; }
        });
    }

    private void ClearStartupResume()
    {
        sessionEndState.Query(null, applicationOnly: true);
        startupConnectionHistory.Clear();
        if (!startupPreferencesAvailable || startupPreferences.Resume == null) return;
        try
        {
            var next = startupPreferences with { Resume = null };
            startupPreferencesStore!.Save(next); startupPreferences = next;
        }
        catch (Exception error) { FailureLog.Record(error, FailureArea.Operation, "application_error", new("Отменить автоподключение", "Настройки", null, "error")); }
    }

    private FrameworkElement StartupControl()
    {
        loadingStartupPreferences = true;
        string[] labels = ["Восстанавливать прежнее подключение", "Подключаться всегда", "Только приложение в трее"];
        string[] tips = ["При входе в Windows восстановить профиль, который работал перед выключением, перезагрузкой или выходом из Windows. Ручное отключение и выход из TARVIS отменяют восстановление.",
            "При входе в Windows подключать указанный профиль. Приложение остаётся в трее.",
            "Запустить значок TARVIS в трее без подключения VPN или прокси."];
        for (int i = 0; i < labels.Length; i++)
        {
            var choice = new RadioButton { Content = labels[i] }; Help(choice, tips[i]); startupMode.Items.Add(choice);
        }
        for (int slot = 0; slot < 3; slot++) startupProfile.Items.Add(new ComboBoxItem { Content = profiles.Profiles[slot].DisplayName });
        Help(startupToggle, "Запустить TARVIS при входе в вашу учётную запись Windows. Окно не открывается; значок появляется в трее. По умолчанию выключено.");
        Help(startupMode, "Выберите, нужно ли подключение при запуске приложения вместе с Windows.");
        Help(startupLastSelected, "Подключать профиль, который был выбран в приложении последним. Снимите галочку, чтобы указать постоянный профиль.");
        Help(startupProfile, "Профиль для автоподключения. Выбор не меняет текущее подключение.");
        startupProblem.FontSize = 12; startupProblem.Visibility = Visibility.Collapsed;
        var profilePanel = new StackPanel { Spacing = 8, Margin = new Thickness(20, 0, 0, 0) };
        profilePanel.Children.Add(startupLastSelected); profilePanel.Children.Add(startupProfile); startupProfilePanel = profilePanel;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(startupToggle); panel.Children.Add(startupMode); panel.Children.Add(profilePanel); panel.Children.Add(startupProblem);
        LoadStartupControls(); loadingStartupPreferences = false;
        startupToggle.Toggled += (_, _) => SaveStartupControls(registration: true);
        startupMode.SelectionChanged += (_, _) => SaveStartupControls();
        startupLastSelected.Checked += (_, _) => SaveStartupControls();
        startupLastSelected.Unchecked += (_, _) => SaveStartupControls();
        startupProfile.SelectionChanged += (_, _) => SaveStartupControls();
        RefreshStartupControls(); return panel;
    }

    private void LoadStartupControls()
    {
        bool previous = loadingStartupPreferences; loadingStartupPreferences = true;
        startupToggle.IsOn = startupEnabled;
        startupMode.SelectedIndex = startupPreferences.Mode switch { StartupConnectionMode.Restore => 0, StartupConnectionMode.Always => 1, _ => 2 };
        startupLastSelected.IsChecked = startupPreferences.ProfileSlot == null;
        startupProfile.SelectedIndex = startupPreferences.ProfileSlot ?? profiles.SelectedSlot;
        loadingStartupPreferences = previous;
    }
    private void SaveStartupControls(bool registration = false)
    {
        if (loadingStartupPreferences || !startupPreferencesAvailable) return;
        try
        {
            var next = new StartupPreferences { Mode = startupMode.SelectedIndex switch { 0 => StartupConnectionMode.Restore, 1 => StartupConnectionMode.Always, _ => StartupConnectionMode.None }, ModeSelected = true,
                ProfileSlot = startupLastSelected.IsChecked == true ? null : startupProfile.SelectedIndex };
            startupPreferencesStore!.Save(next);
            if (registration) StartupRegistration.SetEnabled(startupToggle.IsOn);
            startupPreferences = next; startupEnabled = startupToggle.IsOn;
            string modeName = next.Mode switch { StartupConnectionMode.Restore => "восстановление прежнего подключения", StartupConnectionMode.Always => "подключаться всегда", _ => "только приложение в трее" };
            RecordJournalSuccess($"Автозапуск Windows {(startupEnabled ? "включён" : "выключен")}. Режим: {modeName}.", general: true);
            CancelAutomaticStartup(); ClearStartupResume();
        }
        catch (Exception error)
        {
            FailureLog.Record(error, FailureArea.Operation, "application_error", new("Сохранить настройки автозапуска", "Настройки", null, "error"));
            try { startupPreferencesStore!.Save(startupPreferences); } catch { }
            LoadStartupControls(); notice.Text = "Не удалось сохранить автозапуск. Предыдущая настройка сохранена.";
        }
        RefreshStartupControls();
    }
    private void RefreshStartupControls()
    {
        startupToggle.IsEnabled = startupPreferencesAvailable && !closing && !exitPending;
        startupMode.IsEnabled = startupPreferencesAvailable && startupEnabled && !closing && !exitPending;
        bool always = startupPreferences.Mode == StartupConnectionMode.Always;
        if (startupProfilePanel != null) startupProfilePanel.Visibility = always ? Visibility.Visible : Visibility.Collapsed;
        startupLastSelected.IsEnabled = startupMode.IsEnabled && always;
        startupProfile.IsEnabled = startupLastSelected.IsEnabled && startupLastSelected.IsChecked != true;
        for (int slot = 0; slot < startupProfile.Items.Count; slot++)
            if (startupProfile.Items[slot] is ComboBoxItem item && !Equals(item.Content, profiles.Profiles[slot].DisplayName)) item.Content = profiles.Profiles[slot].DisplayName;
        string problem = "";
        if (startupEnabled && always && vaultAvailable)
        {
            try { problem = AutomaticStartupProfile.Problem(StartupPreferences.AtSlot(profiles, startupPreferences.ProfileSlot ?? profiles.SelectedSlot)); }
            catch { problem = "Проверьте сохранённые настройки выбранного профиля."; }
        }
        if (problem.Length > 0) problem = "Автоподключение недоступно: " + problem;
        if (startupProblem.Text != problem) startupProblem.Text = problem;
        startupProblem.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

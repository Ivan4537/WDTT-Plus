using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox updateChannel = new() { Header = "Канал обновлений", ItemsSource = new[] { "Только стабильные", "Стабильные и бета" } };
    private readonly ToggleSwitch automaticUpdates = new() { Header = "Автоматически проверять обновления", OnContent = "Включено", OffContent = "Отключено" };
    private readonly ComboBox updateInterval = new() { Header = "Период проверки", ItemsSource = new[] { "Каждые 30 минут", "Каждый час", "Каждые 6 часов", "Раз в сутки" }, MaxWidth = 320 };
    private readonly TextBlock updateCheckStatus = Paragraph("Проверка обновлений ещё не выполнялась.");
    private readonly InfoBar applicationUpdateNotice = new() { IsClosable = true, Margin = new Thickness(20, 8, 20, 0), Severity = InfoBarSeverity.Informational };
    private readonly TextBlock applicationUpdateDescription = Paragraph("");
    private readonly ProgressBar updateProgress = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock updateProgressText = Paragraph("");
    private readonly DispatcherTimer applicationUpdateTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private AutomaticUpdateSettings updateSettings = new();
    private AutomaticUpdateSettingsStore? updateSettingsStore;
    private ApplicationUpdate? availableApplicationUpdate;
    private Button? updateActionButton, updateLaterButton, updateCancelButton;
    private CancellationTokenSource? updateCancellation, automaticUpdateCancellation;
    private bool updateInstalling, updateDownloading, updateChecking, updateSettingsLoading, updateInitialized, updatePackageReady, updateRestartRequired, updateNoticeManual;
    private static Version InstalledUpdateVersion => Version.Parse(ApplicationVersion.Split('-')[0]);
    private static long UpdateNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static ApplicationUpdateInstaller UpdateInstaller() => new(typeof(MainWindow).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Where(x => x.Key == "UpdatePublisherSha256").Select(x => x.Value ?? ""));
    private static HttpClient UpdateClient() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.None });

    private void InitializeApplicationUpdates()
    {
        updateSettingsLoading = true;
        try
        {
            updateSettingsStore = new(Path.Combine(ApplicationUpdateInstaller.PrepareDirectory(), "automatic-settings.json"));
            updateSettings = updateSettingsStore.Load(ApplicationVersion.Contains("-beta.", StringComparison.Ordinal));
        }
        catch
        {
            updateSettings.Enabled = false;
            updateCheckStatus.Text = "Не удалось прочитать настройки обновлений. Автопроверка приостановлена; включите её заново в настройках.";
        }
        automaticUpdates.IsOn = updateSettings.Enabled;
        updateChannel.SelectedIndex = updateSettings.IncludePrereleases ? 1 : 0;
        updateInterval.SelectedIndex = Array.IndexOf(AutomaticUpdateSettings.Intervals, updateSettings.IntervalMinutes);
        updateInterval.IsEnabled = updateSettings.Enabled;
        updateSettingsLoading = false;
        automaticUpdates.Toggled += (_, _) => UpdatePreferencesChanged();
        updateChannel.SelectionChanged += (_, _) => UpdatePreferencesChanged();
        updateInterval.SelectionChanged += (_, _) => UpdatePreferencesChanged();
        applicationUpdateTimer.Tick += async (_, _) => await CheckApplicationUpdatesAutomaticallyAsync(false);
        applicationUpdateTimer.Start(); updateInitialized = true;
        Closed += (_, _) => { applicationUpdateTimer.Stop(); automaticUpdateCancellation?.Cancel(); };
    }
    private void UpdatePreferencesChanged()
    {
        if (updateSettingsLoading) return;
        bool channelChanged = updateSettings.IncludePrereleases != (updateChannel.SelectedIndex == 1);
        updateSettings.Enabled = automaticUpdates.IsOn; updateSettings.IncludePrereleases = updateChannel.SelectedIndex == 1;
        if (updateInterval.SelectedIndex >= 0) updateSettings.IntervalMinutes = AutomaticUpdateSettings.Intervals[updateInterval.SelectedIndex];
        updateInterval.IsEnabled = updateSettings.Enabled;
        if (!updateSettings.Enabled || channelChanged) { automaticUpdateCancellation?.Cancel(); updateNoticeManual = false; }
        if (channelChanged) { availableApplicationUpdate = null; updatePackageReady = false; updateSettings.LastCheckedAt = 0; }
        if (SaveUpdatePreferences()) updateCheckStatus.Text = updateSettings.Enabled ?
            "Автопроверка включена. Установка выполняется только после вашего подтверждения." : "Автопроверка отключена. Проверить обновления вручную можно в любое время.";
        RefreshApplicationUpdateNotice();
    }
    private bool SaveUpdatePreferences()
    {
        try
        {
            updateSettingsStore ??= new(Path.Combine(ApplicationUpdateInstaller.PrepareDirectory(), "automatic-settings.json"));
            updateSettingsStore.Save(updateSettings); return true;
        }
        catch { updateCheckStatus.Text = "Не удалось сохранить настройки обновлений. Проверьте доступ к папке приложения."; return false; }
    }
    private void BuildApplicationUpdateNotice()
    {
        updateActionButton = Primary("Скачать обновление", DownloadOrInstallAvailableUpdateAsync);
        updateLaterButton = Button("Отложить на 24 часа", () => { PostponeApplicationUpdate(); return Task.CompletedTask; });
        updateCancelButton = new Button { Content = "Отменить загрузку", Visibility = Visibility.Collapsed };
        updateCancelButton.Click += (_, _) => updateCancellation?.Cancel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(updateActionButton); actions.Children.Add(updateLaterButton); actions.Children.Add(updateCancelButton);
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(applicationUpdateDescription); panel.Children.Add(updateProgress); panel.Children.Add(updateProgressText); panel.Children.Add(actions);
        updateProgressText.Visibility = Visibility.Collapsed;
        updateProgressText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            updateProgressText.Visibility = string.IsNullOrWhiteSpace(updateProgressText.Text) ? Visibility.Collapsed : Visibility.Visible);
        panel.SizeChanged += (_, size) => actions.Orientation = size.NewSize.Width < 520 ? Orientation.Vertical : Orientation.Horizontal;
        applicationUpdateNotice.Content = panel;
        applicationUpdateNotice.CloseButtonClick += (_, _) => PostponeApplicationUpdate();
    }
    private void RefreshApplicationUpdateNotice()
    {
        var update = availableApplicationUpdate;
        applicationUpdateNotice.IsOpen = !closing && update != null && (updateDownloading || updateInstalling ||
            (updateSettings.Enabled || updateNoticeManual || updateRestartRequired) && UpdateNow >= updateSettings.PostponedUntil);
        if (update == null || updateActionButton == null || updateLaterButton == null || updateCancelButton == null) return;
        bool verifiable = UpdateInstaller().CanVerify(update) && ApplicationUpdateTransaction.CanDownload(update, InstalledUpdateVersion);
        applicationUpdateNotice.Title = updateRestartRequired ? "Обновление установлено" : $"Доступен TARVIS {update.DisplayVersion}";
        applicationUpdateDescription.Text = updateRestartRequired ? "Закройте приложение через меню трея и откройте новую версию. Если установщик попросил перезагрузку, перезагрузите Windows." :
            updateInstalling ? "Установщик работает. Дождитесь завершения операции Windows." :
            updatePackageReady ? "Установщик скачан. Перед запуском приложение повторно проверит его подлинность." :
            verifiable ? "Обновление с GitHub. Перед установкой проверяются подпись выпуска, версия и содержимое файла. Ваши профили сохранятся." :
            "Для этого выпуска доступна установка с официальной страницы GitHub.";
        applicationUpdateNotice.IsClosable = !updateDownloading && !updateInstalling;
        updateActionButton.Content = updatePackageReady ? "Установить обновление" : verifiable ? "Скачать обновление" : "Открыть выпуск";
        updateActionButton.Visibility = updateRestartRequired ? Visibility.Collapsed : Visibility.Visible;
        updateActionButton.IsEnabled = !busy && !updateChecking;
        updateLaterButton.IsEnabled = !busy && !updateInstalling;
        updateLaterButton.Visibility = updateDownloading || updateInstalling ? Visibility.Collapsed : Visibility.Visible;
        updateCancelButton.Visibility = updateDownloading ? Visibility.Visible : Visibility.Collapsed;
        updateCancelButton.IsEnabled = updateDownloading && !updateInstalling;
        updateProgress.Visibility = updateDownloading || updateInstalling ? Visibility.Visible : Visibility.Collapsed;
    }
    private void PostponeApplicationUpdate()
    {
        if (updateDownloading || updateInstalling) return;
        updateSettings.Postpone(UpdateNow); updateNoticeManual = false; SaveUpdatePreferences(); applicationUpdateNotice.IsOpen = false;
        updateCheckStatus.Text = "Автоматические проверки и напоминания отложены на 24 часа. Ручная проверка остаётся доступной.";
    }
    private async Task CheckApplicationUpdatesAutomaticallyAsync(bool foreground)
    {
        if (!updateInitialized || closing || busy || updateChecking || activeDialog != null || !AppWindow.IsVisible || !updateSettings.CanCheck(UpdateNow, foreground)) return;
        updateChecking = true;
        using var cancellation = new CancellationTokenSource(); automaticUpdateCancellation = cancellation;
        bool channel = updateSettings.IncludePrereleases;
        updateSettings.LastCheckedAt = UpdateNow; SaveUpdatePreferences();
        try
        {
            using var http = UpdateClient();
            var pending = new ApplicationUpdateTransaction(ApplicationUpdateInstaller.PrepareDirectory(), http, UpdateInstaller()).Recover(InstalledUpdateVersion);
            if (pending?.Phase == "restart_required")
            { availableApplicationUpdate = pending.Update; updateRestartRequired = true; return; }
            if (pending != null && pending.Phase is ("ready" or "install_interrupted") &&
                (pending.Update.Label.Length == 0 || channel) && UpdateInstaller().CanVerify(pending.Update))
            { availableApplicationUpdate = pending.Update; updatePackageReady = true; }
            var update = await new ApplicationUpdates(http).CheckAsync(InstalledUpdateVersion, cancellation.Token, channel);
            if (closing || !updateSettings.Enabled || channel != updateSettings.IncludePrereleases || cancellation.IsCancellationRequested) return;
            if (update != null && !updateRestartRequired && (availableApplicationUpdate == null || update.Version >= availableApplicationUpdate.Version))
            { if (availableApplicationUpdate != update) updatePackageReady = false; availableApplicationUpdate = update; }
            updateCheckStatus.Text = update == null ? "Проверено: обновлений в выбранном канале нет." : $"Найдена версия {update.DisplayVersion}.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (UpdatePackageException error) { updateCheckStatus.Text = error.Message; }
        catch { updateCheckStatus.Text = "Не удалось проверить обновления. Приложение повторит проверку позже; ручная проверка также доступна."; }
        finally { automaticUpdateCancellation = null; updateChecking = false; RefreshApplicationUpdateNotice(); }
    }
    private async Task CheckApplicationUpdatesAsync()
    {
        if (updateChecking) { notice.Text = "Проверка обновлений уже выполняется. Дождитесь результата."; return; }
        updateChecking = true; updateNoticeManual = true;
        using var cancellation = new CancellationTokenSource(); updateCancellation = cancellation;
        using var http = UpdateClient();
        try
        {
            var transaction = new ApplicationUpdateTransaction(ApplicationUpdateInstaller.PrepareDirectory(), http, UpdateInstaller());
            var pending = transaction.Recover(InstalledUpdateVersion);
            if (pending?.Phase == "restart_required") { availableApplicationUpdate = pending.Update; updateRestartRequired = true; RefreshApplicationUpdateNotice(); return; }
            if (pending != null && pending.Phase is ("ready" or "install_interrupted") &&
                (pending.Update.Label.Length == 0 || updateSettings.IncludePrereleases) && UpdateInstaller().CanVerify(pending.Update))
            { availableApplicationUpdate = pending.Update; updatePackageReady = true; }
            else
            {
                notice.Text = "Проверяю выпуски Windows…"; updateSettings.LastCheckedAt = UpdateNow; SaveUpdatePreferences(); updateCheckStatus.Text = notice.Text;
                availableApplicationUpdate = await new ApplicationUpdates(http).CheckAsync(InstalledUpdateVersion, cancellation.Token, updateSettings.IncludePrereleases);
                updatePackageReady = false;
            }
            if (availableApplicationUpdate == null) { notice.Text = "Обновлений Windows в выбранном канале не найдено."; updateCheckStatus.Text = notice.Text; return; }
            updateCheckStatus.Text = $"Доступна версия {availableApplicationUpdate.DisplayVersion}.";
            updateSettings.PostponedUntil = 0; SaveUpdatePreferences(); RefreshApplicationUpdateNotice();
            var update = availableApplicationUpdate;
            bool verifiable = UpdateInstaller().CanVerify(update) && ApplicationUpdateTransaction.CanDownload(update, InstalledUpdateVersion);
            var prompt = Dialog("Доступно обновление Windows", Paragraph($"Версия {update.DisplayVersion}, {DataSize.Format(update.Bytes)}. " +
                (verifiable ? "Профили сохранятся. Установка потребует отдельного подтверждения." : "Встроенная проверка этого выпуска недоступна; можно открыть официальную страницу GitHub.")),
                updatePackageReady ? "Установить" : verifiable ? "Скачать" : "Открыть выпуск");
            prompt.CloseButtonText = "Отложить на 24 часа";
            if (await prompt.ShowAsync() == ContentDialogResult.Primary) await DownloadOrInstallAvailableUpdateAsync();
            else PostponeApplicationUpdate();
        }
        catch (UpdatePackageException error) { throw new ProfileEditException(error.Message); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { throw new ProfileEditException("Проверка обновлений заняла слишком много времени. Повторите её позже."); }
        catch (HttpRequestException) { throw new ProfileEditException("Не удалось проверить обновления на GitHub. Проверьте интернет и повторите запрос позже."); }
        finally { updateChecking = false; updateCancellation = null; RefreshApplicationUpdateNotice(); }
    }
    private async Task DownloadOrInstallAvailableUpdateAsync()
    {
        var update = availableApplicationUpdate; if (update == null) return;
        using var cancellation = new CancellationTokenSource(); updateCancellation = cancellation;
        using var http = UpdateClient();
        try
        {
            var installer = UpdateInstaller();
            if (!installer.CanVerify(update) || !ApplicationUpdateTransaction.CanDownload(update, InstalledUpdateVersion))
            { await Windows.System.Launcher.LaunchUriAsync(update.Release); return; }
            var transaction = new ApplicationUpdateTransaction(ApplicationUpdateInstaller.PrepareDirectory(), http, installer);
            var pending = transaction.Recover(InstalledUpdateVersion);
            updatePackageReady = pending != null && pending.Update == update && pending.Phase is ("ready" or "install_interrupted");
            if (pending != null && !updatePackageReady)
            {
                if (pending.Phase == "restart_required") { updateRestartRequired = true; return; }
                if (!await ConfirmAsync("Заменить скачанное обновление?", $"Сохранена версия {pending.Update.DisplayVersion}. Скачать вместо неё {update.DisplayVersion}?", "Заменить")) return;
                transaction.Discard();
            }
            if (!updatePackageReady)
            {
                updateDownloading = true; updateProgress.IsIndeterminate = false; updateProgress.Value = 0; RefreshApplicationUpdateNotice();
                try { await DownloadUpdateWithDialogAsync(transaction, update, cancellation); updatePackageReady = true; }
                finally { updateDownloading = false; RefreshApplicationUpdateNotice(); }
                updateProgressText.Text = "Загрузка завершена. Подлинность установщика проверена.";
            }
            await InstallUpdateAsync(transaction, update, InstalledUpdateVersion);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { updateProgressText.Text = "Загрузка отменена. Установленные файлы и профили не изменялись."; notice.Text = updateProgressText.Text; }
        catch (OperationCanceledException) { throw new ProfileEditException("Загрузка заняла слишком много времени. Повторите её позже."); }
        catch (UpdatePackageException error) { updateProgressText.Text = error.Message; throw new ProfileEditException(error.Message); }
        catch (HttpRequestException) { throw new ProfileEditException("Не удалось скачать обновление. Проверьте интернет и повторите загрузку."); }
        catch (IOException) { throw new ProfileEditException("Не удалось сохранить обновление. Проверьте свободное место и доступ к папке приложения, затем повторите загрузку."); }
        finally { updateCancellation = null; updateDownloading = false; RefreshApplicationUpdateNotice(); }
    }
    private async Task DownloadUpdateWithDialogAsync(ApplicationUpdateTransaction transaction, ApplicationUpdate update, CancellationTokenSource cancellation)
    {
        var stage = InformationHeading("Скачиваем обновление…");
        var amount = Paragraph($"0 из {DataSize.Format(update.Bytes)}");
        var percent = new TextBlock { Text = "0%", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 240 };
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(Paragraph($"TARVIS {update.DisplayVersion} · GitHub"));
        panel.Children.Add(stage); panel.Children.Add(percent); panel.Children.Add(bar); panel.Children.Add(amount);
        panel.Children.Add(Paragraph("После загрузки проверим подлинность файла. Установка — только после подтверждения."));
        var dialog = Dialog("Обновление TARVIS", panel, preferredWidth: 480);
        dialog.CloseButtonText = "Отменить загрузку";
        bool finished = false;
        void Cancel()
        {
            cancellation.Cancel(); stage.Text = "Отменяем загрузку…";
        }
        dialog.CloseButtonClick += (_, e) => { if (!finished) { e.Cancel = true; Cancel(); } };
        dialog.Closing += (_, e) => { if (!finished) { e.Cancel = true; Cancel(); } };
        var progress = new Progress<ApplicationUpdateProgress>(value =>
        {
            if (finished || closing || cancellation.IsCancellationRequested) return;
            bool verifying = value.Phase == "verifying";
            bar.IsIndeterminate = updateProgress.IsIndeterminate = verifying;
            bar.Value = updateProgress.Value = value.Percent;
            percent.Text = verifying ? "" : $"{value.Percent}%";
            stage.Text = verifying ? "Проверяем обновление…" : "Скачиваем обновление…";
            amount.Text = verifying ? "Подпись выпуска и содержимое установщика" :
                $"Скачано {DataSize.Format(value.DownloadedBytes)} из {DataSize.Format(value.TotalBytes)}";
            updateProgressText.Text = stage.Text + " " + amount.Text;
        });
        var shown = dialog.ShowAsync();
        try { await transaction.DownloadAsync(update, InstalledUpdateVersion, token: cancellation.Token, detail: progress); }
        finally { finished = true; dialog.Hide(); await shown; }
    }

    private async Task InstallUpdateAsync(ApplicationUpdateTransaction transaction, ApplicationUpdate update, Version installed)
    {
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения профиля, затем установите обновление.");
        var prompt = Dialog("Установить обновление?", Paragraph($"Версия {update.DisplayVersion}. Windows может показать неизвестного издателя и запросит права администратора. Подключение прервётся; сохранённые профили и настройки останутся."), "Установить");
        prompt.CloseButtonText = "Позже";
        if (await prompt.ShowAsync() != ContentDialogResult.Primary) { PostponeApplicationUpdate(); return; }
        updateInstalling = true; updateProgress.IsIndeterminate = true; RefreshUiState(); RefreshApplicationUpdateNotice();
        try
        {
            int result = await transaction.InstallAsync(installed, ApplicationUpdateInstaller.RunAsync, updateCancellation!.Token);
            updateRestartRequired = result is 0 or 3010;
            notice.Text = result switch
            {
                0 => "Установка завершена. Закройте TARVIS через меню трея и откройте новую версию.",
                3010 => "Установка завершена. Для применения обновления перезагрузите Windows.",
                1602 => "Установка отменена. Скачанный пакет сохранён для повторной проверки и установки.",
                _ => $"Установщик не завершил обновление. Код {result}. Можно повторить установку через проверку обновлений."
            };
            updateProgressText.Text = notice.Text;
        }
        finally { updateInstalling = false; RefreshUiState(); RefreshApplicationUpdateNotice(); }
    }
    private async Task DiscardUpdateAsync()
    {
        if (!await ConfirmAsync("Удалить скачанное обновление?", "Будут удалены только установщик и его состояние загрузки. Приложение и сохранённые профили останутся.", "Удалить пакет")) return;
        using var http = UpdateClient();
        try { new ApplicationUpdateTransaction(ApplicationUpdateInstaller.PrepareDirectory(), http, UpdateInstaller()).Discard(); }
        catch (UpdatePackageException error) { throw new ProfileEditException(error.Message); }
        updatePackageReady = false; updateRestartRequired = false; updateProgressText.Text = ""; RefreshApplicationUpdateNotice();
        notice.Text = "Скачанный пакет удалён. Можно заново проверить выпуски.";
    }
}

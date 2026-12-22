using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Platform;
using Windows.ApplicationModel.DataTransfer;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private const string IssueChooser = "https://github.com/Ivan4537/WDTT-Plus/issues/new/choose";
    private static string DiagnosticFileName(string kind) => "TARVIS_Windows_" + kind + "_" + DateTimeOffset.Now.ToString("dd.MM.yyyy_HH-mm-ss", CultureInfo.InvariantCulture);
    private readonly TextBlock supportReportState = Paragraph("");
    private readonly StackPanel supportReportPreview = new() { Spacing = 8 };
    private readonly StackPanel serverDiagnosticResults = new() { Spacing = 12 };
    private readonly TextBlock serverDiagnosticState = Paragraph("Проверка ещё не выполнялась.");
    private string? serverDiagnosticText;
    private int serverDiagnosticSlot = -1;
    private ServerAccess? serverDiagnosticTarget;
    private Button? serverDiagnosticCopy, serverDiagnosticSave, serverDiagnosticRun;
    private static async Task OpenIssueChooserAsync()
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(IssueChooser)))
            throw new ProfileEditException("Не удалось открыть GitHub. Проверьте браузер для HTTPS-ссылок в Windows.");
    }
    private void BuildSupportDiagnosticsPage()
    {
        AddCard("Отчёт о приложении и устройстве", "", supportReportState,
            ActionButtons(Button("Копировать отчёт", CopyDiagnosticsAsync), Button("Сохранить отчёт", () => SaveReportAsync(false))),
            Button("Сообщить об ошибке или предложить улучшение", OpenIssueChooserAsync));
        body.Children.Add(Details("Состав отчёта", supportReportPreview));
        supportReportState.Text = "Отчёт собирается при копировании или сохранении.";
        supportReportPreview.Children.Add(Paragraph("Для ошибок приложения: версии Windows и компонентов, состояние службы и сохранённого профиля, параметры окна и доступные сведения о сбоях. Сетевой отчёт с журналом — в разделе «Состояние подключения»."));
    }
    private async Task<string> CollectClientSupportReportAsync(bool networkReport = false)
    {
        var started = DateTimeOffset.Now;
        long startedTicks = Stopwatch.GetTimestamp();
        var reportSnapshot = snapshot;
        int selectedSlot = profiles.SelectedSlot;
        int reportSlot = networkReport ? ConnectionDiagnostics.ReportSlot(reportSnapshot, selectedSlot) : selectedSlot;
        var data = new List<DiagnosticFact>();
        void Add(string group, string key, object? value) => data.Add(new(group, key, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "не определено"));
        Add("Приложение", "Версия", ApplicationVersion); Add("Приложение", "Дата выпуска", ApplicationReleaseDate);
        Add("Приложение", ".NET", RuntimeInformation.FrameworkDescription);
        Add("Приложение", "Архитектура процесса", RuntimeInformation.ProcessArchitecture);
        foreach (string component in new[] { "Tarvis.App.exe", "Microsoft.UI.Xaml.dll", "Microsoft.WindowsAppRuntime.dll" })
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, component);
                Add("Приложение", component, File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : "не найден отдельный файл");
            }
            catch { Add("Приложение", component, "не удалось прочитать версию"); }
        }
        Add("Устройство и Windows", "Версия ОС", Environment.OSVersion.Version);
        Add("Устройство и Windows", "Архитектура ОС", RuntimeInformation.OSArchitecture);
        Add("Устройство и Windows", "Логических процессоров", Environment.ProcessorCount);
        Add("Устройство и Windows", "Язык интерфейса", CultureInfo.CurrentUICulture.Name);
        Add("Устройство и Windows", "Сеть доступна Windows", System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable());
        if (networkReport) data.AddRange(await Task.Run(NetworkAccessDiagnostics.Collect));
        Add("Локальная служба", "Установка назначена другой учётной записи", PipeClient.IsConfiguredForAnotherUser());
        Add("Локальная служба", "Доступ", uiServiceAvailable ? "подтверждён" : LocalServiceAccess.Message(serviceAccessCode));
        if (LocalServiceAccess.KnownCode(serviceAccessCode)) Add("Локальная служба", "Код", serviceAccessCode);
        using (var process = Process.GetCurrentProcess())
        {
            Add("Устройство и Windows", "Память процесса", DataSize.Format(process.WorkingSet64));
            Add("Устройство и Windows", "Время работы приложения, с", Math.Max(0, (long)(DateTime.Now - process.StartTime).TotalSeconds));
        }
        var root = ((FrameworkElement)Content).XamlRoot;
        Add("Окно и интерфейс", "Размер окна", $"{AppWindow.Size.Width} × {AppWindow.Size.Height}");
        Add("Окно и интерфейс", "Масштаб XAML", root?.RasterizationScale.ToString("0.##", CultureInfo.InvariantCulture) ?? "не определён");
        Add("Окно и интерфейс", "Тема", ((FrameworkElement)Content).ActualTheme);
        Add("Окно и интерфейс", "Режим меню", navigation.DisplayMode);
        Add("Окно и интерфейс", "Открыт диалог", activeDialog != null);
        Add("Окно и интерфейс", "Есть несохранённые правки", dirty);
        Add("Сохранённые настройки", "Выбранный профиль", selectedSlot + 1);
        if (networkReport) Add("Сохранённые настройки", "Профиль отчёта", reportSlot + 1);
        var profile = profiles.Profiles[reportSlot];
        Add("Сохранённые настройки", "Источник профиля", profile.Managed ? "сервис" : "обычный");
        Add("Сохранённые настройки", "Режим", profile.Mode is "vpn" or "auto" or "socks5" or "http" ? profile.Mode : "некорректный");
        Add("Сохранённые настройки", "Адрес заполнен", profile.Connection.Host.Length > 0);
        Add("Сохранённые настройки", "Пароль заполнен", profile.Connection.Password.Length > 0);
        Add("Сохранённые настройки", "ВК-хеши", profile.VkTeams ? "не используются" : profile.Connection.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length.ToString());
        Add("Сохранённые настройки", "Потоки / максимум", $"{profile.Workers} / {profile.Connection.MaxWorkers}");
        Add("Сохранённые настройки", "Маршрутизация адресов", RoutingPresentation.Description(profile.Routing.Mode));
        Add("Сохранённые настройки", "Маршрутизация приложений", profile.Routing.Applications.Mode is "all" or "include" or "exclude" ? profile.Routing.Applications.Mode : "некорректный");
        Add("Сохранённые настройки", "Приложений в списке", profile.Routing.Applications.Paths.Count());
        Add("Сохранённые настройки", "SSH-доступ сохранён", profile.Server != null);
        Add("Параметры транспорта", "Только TURN TCP/TLS", profile.StreamOnly);
        Add("Параметры транспорта", "Резерв групп хешей", !profile.VkTeams && profile.Options.HashFallback);
        Add("Параметры транспорта", "Конфигурация при старте", profile.Options.ConfigFirstStart);
        data.AddRange(VkAccountDiagnostics.Facts(profile, vkAccounts.LoadedView(profiles, reportSlot)));
        data.AddRange(VkAccountDiagnostics.OperationFacts(reportSnapshot));
        Add("Параметры транспорта", "Быстрые ВК-звонки", !profile.VkTeams && !profile.VkAuthorized && profile.Options.VkCallsPreflight);
        Add("Параметры транспорта", "SOCKS UDP", profile.Options.ProxyUdp);
        Add("Параметры транспорта", "Аутентификация прокси", profile.Options.ProxyAuthentication);
        Add("Параметры транспорта", "CAPTCHA", profile.VkTeams ? "не используется" : profile.Options.CaptchaMode is "auto" or "wv" or "rjs" ? profile.Options.CaptchaMode : "не определено");
        try { Add("Приложение", "WebView2", Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { Add("Приложение", "WebView2", "версия недоступна"); }
        if (networkReport && (reportSnapshot?.VkTeams == true || profile.VkTeams))
        {
            Add("Сервис ВК Teams", "Проверка", "Прямой HTTPS без входа, создания гостя или звонка. Ответ узла не подтверждает выдачу гостевого доступа.");
            foreach (var probe in await TeamsServiceNetwork.CollectAsync()) Add("Сервис ВК Teams", probe.Host, TeamsServiceDiagnostics.Describe(probe));
        }
        Add("Автозапуск", "Запуск с Windows", startupEnabled);
        Add("Автозапуск", "Режим", startupPreferences.Mode);
        Add("Автозапуск", "Профиль", startupPreferences.ProfileSlot is int startupSlot ? (startupSlot + 1).ToString(CultureInfo.InvariantCulture) : "последний выбранный");
        Add("Обновления", "Автопроверка", updateSettings.Enabled);
        Add("Обновления", "Интервал, минут", updateSettings.IntervalMinutes);
        Add("Обновления", "Бета-канал", updateSettings.IncludePrereleases);
        var connection = networkReport ? DiagnosticReport.Build(reportSnapshot, proxyCheck) :
            "Состояние: " + StatusText.State(reportSnapshot?.State ?? "disconnected");
        var errors = FailureLog.Read();
        var journal = networkReport ? JournalExport(includeFailures: false, connectionSlot: reportSlot) : "";
        string appAssembly = typeof(MainWindow).Assembly.Location;
        string coreAssembly = typeof(SupportDiagnostics).Assembly.Location;
        var identities = await Task.Run(() => new[] {
            SupportDiagnostics.ComponentSha256(appAssembly), SupportDiagnostics.ComponentSha256(coreAssembly)
        });
        Add("Сборка", "SHA-256 приложения", identities[0]);
        Add("Сборка", "SHA-256 компонентов подключения", identities[1]);
        var events = await Task.Run(WindowsCrashEvents.Read);
        Add("Ошибки Windows", "Доступ к журналу", events.State);
        Add("Сбор отчёта", "Начало", started.ToString("dd.MM.yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture));
        Add("Сбор отчёта", "Длительность, мс", (long)Stopwatch.GetElapsedTime(startedTicks).TotalMilliseconds);
        Add("Сбор отчёта", "Снимок", "Состояние снято перед чтением компонентов и событий Windows. Это последовательные проверки, а не атомарный снимок.");
        string report = SupportDiagnostics.Build(data, connection, errors, events.Crashes, networkReport) +
            (journal.Length > 0 ? "\n\n" + journal : "");
        if (!networkReport)
        {
            supportReportState.Text = "Отчёт собран · " + DateTimeOffset.Now.ToString("dd.MM.yyyy HH:mm:ss");
            supportReportPreview.Children.Clear(); supportReportPreview.Children.Add(InformationView(report));
        }
        return report;
    }
    private void BuildServerDiagnosticsPage()
    {
        serverDiagnosticRun = Button("Проверить сервер", RunServerDiagnosticsAsync);
        serverDiagnosticCopy = Button("Копировать отчёт", () =>
        {
            EnsureServerDiagnosticResult(); var package = new DataPackage(); package.SetText(serverDiagnosticText!); Clipboard.SetContent(package);
            ShowSuccess("Отчёт сервера скопирован."); return Task.CompletedTask;
        });
        serverDiagnosticSave = Button("Сохранить отчёт", SaveServerDiagnosticAsync);
        AddCard("Свой сервер", "", serverDiagnosticState, serverDiagnosticRun,
            ActionButtons(serverDiagnosticCopy, serverDiagnosticSave), Button("Сообщить о проблеме", OpenIssueChooserAsync));
        body.Children.Add(serverDiagnosticResults);
        RefreshServerDiagnosticControls();
    }
    private bool CurrentServerDiagnostic() => serverDiagnosticText != null && serverDiagnosticSlot == profiles.SelectedSlot &&
        serverDiagnosticTarget != null && !profiles.Profiles[profiles.SelectedSlot].Managed &&
        SameServerTarget(profiles.Profiles[profiles.SelectedSlot].Server, serverDiagnosticTarget);
    private static bool SameServerTarget(ServerAccess? left, ServerAccess right) => left != null &&
        left.Host == right.Host && left.Port == right.Port && left.User == right.User && left.HostKey == right.HostKey &&
        left.Password == right.Password && left.PrivateKey == right.PrivateKey && left.Passphrase == right.Passphrase &&
        left.MainPassword == right.MainPassword && left.Sudo == right.Sudo;
    private void EnsureServerDiagnosticResult()
    { if (!CurrentServerDiagnostic()) throw new ProfileEditException("Сначала проверьте сервер выбранного профиля."); }
    private void RefreshServerDiagnosticControls()
    {
        bool own = !profiles.Profiles[profiles.SelectedSlot].Managed && profiles.Profiles[profiles.SelectedSlot].Server != null;
        if (destinations.TryGetValue("Диагностика сервера", out var destination))
            destination.Visibility = VisibleSection("Диагностика сервера") == "Диагностика сервера" ? Visibility.Visible : Visibility.Collapsed;
        if (!own && currentSection == "Диагностика сервера") DispatcherQueue.TryEnqueue(() => NavigateTo("Приложение и устройство"));
        if (serverDiagnosticRun != null) serverDiagnosticRun.IsEnabled = own && !busy;
        if (serverDiagnosticCopy != null) serverDiagnosticCopy.IsEnabled = !busy && CurrentServerDiagnostic();
        if (serverDiagnosticSave != null) serverDiagnosticSave.IsEnabled = !busy && CurrentServerDiagnostic();
        if (serverDiagnosticTarget != null && (serverDiagnosticSlot != profiles.SelectedSlot || !own ||
            !SameServerTarget(profiles.Profiles[profiles.SelectedSlot].Server, serverDiagnosticTarget)))
        {
            serverDiagnosticText = null; serverDiagnosticTarget = null; serverDiagnosticSlot = -1;
            serverDiagnosticResults.Children.Clear(); serverDiagnosticState.Text = "Проверка ещё не выполнялась.";
        }
        if (!own) serverDiagnosticState.Text = "Добавьте свой сервер и сохраните SSH-доступ в разделе «Свой сервер». Для готового профиля эта проверка недоступна.";
    }
    private async Task RunServerDiagnosticsAsync()
    {
        int slot = profiles.SelectedSlot; var target = ServerTarget();
        var connection = profiles.Profiles[slot].Connection;
        using var cancellation = new CancellationTokenSource(); serverCancellation = cancellation;
        serverDiagnosticSlot = slot; serverDiagnosticTarget = target;
        serverDiagnosticText = null; serverDiagnosticResults.Children.Clear(); serverDiagnosticState.Text = "Проверяем систему и службу TARVIS…";
        try
        {
            var report = await new ServerDiagnostics(new SshDeployTransport(), new AdminClient(new SshAdminTransport()))
                .CollectAsync(target, connection.DtlsPort, connection.WgPort, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (closing || profiles.SelectedSlot != slot || !SameServerTarget(profiles.Profiles[slot].Server, target)) return;
            serverDiagnosticSlot = slot; serverDiagnosticTarget = target; serverDiagnosticText = report.Text(slot) +
                "\nОтчёт создан приложением: TARVIS Windows " + ApplicationVersion + " от " + ApplicationReleaseDate +
                "\nWindows: " + Environment.OSVersion.Version + "; архитектура приложения: " + RuntimeInformation.ProcessArchitecture;
            serverDiagnosticState.Text = (report.Items.Any(x => x.Warning) ? "Есть замечания" : "Проверка завершена") + " · " + report.CheckedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
            foreach (var item in report.Items)
                serverDiagnosticResults.Children.Add(Details(item.Title + " · " + item.Status, Selectable(item.Detail)));
        }
        catch (OperationCanceledException)
        {
            serverDiagnosticState.Text = "Проверка остановлена. Её можно запустить снова.";
            throw;
        }
        catch
        {
            serverDiagnosticState.Text = "Не удалось завершить проверку. Подробности — в уведомлении выше.";
            throw;
        }
        finally { serverCancellation = null; }
    }
    private async Task SaveServerDiagnosticAsync()
    {
        EnsureServerDiagnosticResult(); string text = serverDiagnosticText!;
        var picker = SavePicker("Reports", DiagnosticFileName("Диагностика-сервера")); picker.FileTypeChoices.Add("Текстовый отчёт", new List<string> { ".txt" });
        var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync()); if (file == null) return;
        await LocalDocuments.WriteAsync(file.Path, text, overwrite: true); ShowSuccess("Отчёт сервера сохранён.");
    }
}

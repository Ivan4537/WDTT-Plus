using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Tarvis.Core;
using Tarvis.Protocol;
using System.Runtime.InteropServices;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private ImportDocument? pendingDocument;
    private string? pendingDocumentName;
    private TextBlock? importDescription;
    private Button? importAction;
    private FrameworkElement? pendingBackupCard;
    private TextBlock? pendingBackupDescription;

    private ContentDialog? activeDialog;
    private ContentDialog Dialog(string title, object content, string? primary = null, bool scrollContent = true, double? preferredWidth = null)
    {
        if (content is UIElement element)
        {
            ApplyContextHelp(element);
            if (scrollContent)
            {
                var scroll = content as ScrollViewer ?? new ScrollViewer { Content = element };
                scroll.MaxHeight = Math.Min(scroll.MaxHeight, Math.Max(220, Math.Min(540, ((FrameworkElement)Content).XamlRoot.Size.Height - 180)));
                scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                scroll.HorizontalScrollMode = ScrollMode.Disabled;
                scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                // WinUI scrollbars overlay the viewport. Keep their whole hit area
                // clear, including when accessibility makes the bar stay expanded.
                var padding = scroll.Padding;
                scroll.Padding = new Thickness(padding.Left, padding.Top, Math.Max(20, padding.Right), Math.Max(4, padding.Bottom));
                content = scroll;
            }
        }
        var dialog = new ContentDialog
        {
            XamlRoot = ((FrameworkElement)Content).XamlRoot, RequestedTheme = ((FrameworkElement)Content).ActualTheme, Title = title, Content = content,
            PrimaryButtonText = primary ?? "", CloseButtonText = primary == null ? "Закрыть" : "Отмена",
            DefaultButton = ContentDialogButton.Close
        };
        if (preferredWidth is double width)
        {
            width = Math.Min(width, Math.Max(280, dialog.XamlRoot.Size.Width - 48));
            dialog.Resources["ContentDialogMinWidth"] = width;
            dialog.Resources["ContentDialogMaxWidth"] = width;
        }
        void TemplateHelpReady(object? sender, object args)
        {
            if (ReferenceEquals(activeDialog, dialog) && HelpDialogButtons(dialog)) dialog.LayoutUpdated -= TemplateHelpReady;
        }
        dialog.Opened += (_, _) =>
        {
            activeDialog = dialog;
            SetBusyVisual(busy); RefreshUiState();
            if (dialog.Content is UIElement current) ApplyContextHelp(current);
            // WinUI can raise Opened before its native template children are
            // attached. Add their help on the first layout that contains them.
            if (!HelpDialogButtons(dialog)) dialog.LayoutUpdated += TemplateHelpReady;
        };
        dialog.Closed += (_, _) => { dialog.LayoutUpdated -= TemplateHelpReady; CloseHelpTips(); if (ReferenceEquals(activeDialog, dialog)) activeDialog = null; SetBusyVisual(busy); RefreshUiState(); };
        return dialog;
    }
    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch };
    private async Task<bool> ConfirmAsync(string title, string text, string action)
    {
        await RevealForInteractionAsync();
        return await Dialog(title, Paragraph(text), action).ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task OpenTransferAsync()
    {
        var picker = OpenPicker("Connections");
        picker.FileTypeFilter.Add(".wdtt");
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync());
        if (file == null) return;
        StageDocument(await ReadImportFileAsync(file.Path), Path.GetFileName(file.Path));
        await ImportAsync();
    }

    private void StageDocument(string value, string? sourceName = null)
    {
        var document = ImportDocument.Parse(value);
        loading = true;
        import.Text = document.Destination == ImportDestination.ManagedProfile || value.TrimStart().StartsWith("wdtt://connect", StringComparison.OrdinalIgnoreCase) ? document.Content : "";
        loading = false;
        pendingDocument = document; pendingDocumentName = sourceName; RefreshImportPresentation();
        notice.Text = document.Description;
    }
    private void RefreshImportPresentation()
    {
        string source = string.IsNullOrEmpty(pendingDocumentName) ? "" : $"Файл: {pendingDocumentName}\n";
        if (importDescription != null) importDescription.Text = source + (pendingDocument?.Description ?? "Вставьте ссылку подключения или выберите файл .wdtt. Копия сервера откроет отдельный план восстановления.");
        if (pendingBackupDescription != null) pendingBackupDescription.Text = source + "Сначала выберите сервер и введите пароль файла. Изменения возможны только после проверки и подтверждения плана.";
        if (importAction != null) importAction.Content = pendingDocument?.Action ?? "Импортировать подключение";
        if (pendingBackupCard != null) pendingBackupCard.Visibility = pendingDocument?.Destination == ImportDestination.ServerRestore ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ClearPendingDocument()
    {
        pendingDocument = null; pendingDocumentName = null; loading = true; import.Text = ""; loading = false;
        RefreshImportPresentation();
    }

    private async Task ImportAsync()
    {
        string value = pendingDocument?.Content ?? import.Text;
        if (value.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.TrimStart().StartsWith("wdtt://return", StringComparison.OrdinalIgnoreCase))
        {
            Uri document;
            try { document = RemoteDocuments.ActivationDocument(value); }
            catch (FormatException) { throw new ProfileEditException("Ссылка не распознана как подключение TARVIS. Вставьте полную ссылку подключения, полученную от владельца сервера или вашего сервиса.", "import_link"); }
            await ReceiveManagedAsync(document.AbsoluteUri); return;
        }
        var kind = TransferDocuments.Identify(value);
        ConnectionSettings connection;
        switch (kind)
        {
            case TransferKind.Connection:
                try { connection = ConnectionLink.Parse(value, allowMissingHashes: true); }
                catch (FormatException) { throw new ProfileEditException("Ссылка подключения повреждена или неполна. Получите полную ссылку у владельца сервера и вставьте её заново.", "import_link"); }
                break;
            case TransferKind.AdminSettings:
                var entry = new SecretBox { Header = "Пароль файла" };
                if (await Dialog("Открыть настройки Android", entry, "Открыть").ShowAsync() != ContentDialogResult.Primary) { entry.Password = ""; return; }
                char[] passphrase = entry.Password.ToCharArray(); entry.Password = "";
                IReadOnlyList<AdminConnectionCandidate> choices;
                try { choices = await Task.Run(() => AdminConnectionImport.Read(TransferDocuments.Decrypt(value, passphrase, kind))); }
                finally { Array.Clear(passphrase); }
                if (choices.Count == 0) throw new ProfileEditException("В файле нет обычных подключений для переноса. Управляемые профили Android не экспортирует.");
                var selection = new ComboBox { Header = "Подключение из Android", ItemsSource = choices, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                var panel = new StackPanel { Spacing = 12 };
                panel.Children.Add(Paragraph("Переносится одно подключение: адрес, порты, пароль, основные VK-хеши, название и лимит потоков. Настройки сервера, SSH, маршрутизации, резервный VK-хеш и дополнительные параметры транспорта не переносятся. Для прокси будут использованы начальные настройки Windows."));
                panel.Children.Add(selection);
                if (await Dialog("Выберите подключение", panel, "Продолжить").ShowAsync() != ContentDialogResult.Primary) return;
                connection = ((AdminConnectionCandidate)selection.SelectedItem).Connection;
                break;
            case TransferKind.Client:
                TransferDocuments.DecodeClient(value);
                await Dialog("Запись клиента", Paragraph("Это запись клиента для администрирования сервера. В ней нет адреса сервера, поэтому она не заменяет профиль подключения. Откройте «Свой сервер → Клиенты сервера → Добавить клиента»." )).ShowAsync();
                return;
            case TransferKind.ServerBackup:
                if (pendingDocument == null) StageDocument(value);
                NavigateTo("Резервные копии");
                await RevealTargetAsync(pendingBackupCard);
                await RestorePendingBackupAsync();
                return;
            case TransferKind.PlainServerBackup:
                await Dialog("Нужна защищённая копия сервера", Paragraph("Экспортируйте полную резервную копию сервера в зашифрованный .wdtt с паролем. Открытый JSON не применяется к серверу.")).ShowAsync();
                return;
            case TransferKind.PlainAdminSettings:
                await Dialog("Нужен защищённый файл", Paragraph("Экспортируйте настройки Android в зашифрованный файл .wdtt с паролем. Открытый JSON настроек администратора здесь не импортируется.")).ShowAsync();
                return;
            default: throw new FormatException();
        }
        int slot = profiles.SelectedSlot;
        var candidate = ProfileEdits.ImportConnection(profiles, slot, connection);
        candidate.Profiles[slot].Mode = "vpn";
        int count = candidate.Profiles[slot].Connection.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
        string preview = $"Будет заменён профиль «{profiles.Profiles[slot].DisplayName}».\n\nНазвание: {candidate.Profiles[slot].DisplayName}\nСервер: {connection.Host}\nDTLS: {connection.DtlsPort} · WG: {connection.WgPort}\nVK-хешей: {count}\nЛимит потоков: {(connection.MaxWorkers == 0 ? "не задан" : connection.MaxWorkers.ToString())}\n\nПароль и хеши скрыты. Настройки прокси и транспорта будут сброшены к начальным.";
        if (count == 0) preview += "\nВ режиме «Без аккаунта» ВК-хеши не нужны. Для других режимов добавьте свои ВК-хеши.";
        if (dirty) preview += "\nНесохранённые изменения будут потеряны.";
        if (profiles.Profiles[slot].Server != null) preview += "\nСохранённый локальный SSH-доступ этого профиля будет удалён.";
        if (!await ConfirmAsync("Импорт подключения", preview, "Заменить профиль")) return;
        await RemoveVkProfileAsync(slot);
        Commit(candidate);
        ClearPendingDocument(); notice.Text = "Подключение добавлено. Нажмите «Подключить», чтобы включить VPN."; NavigateTo("Подключение");
    }

    private async Task ExportAsync(bool toFile)
    {
        string link = ProfileEdits.ExportConnection(Draft(), profiles.SelectedSlot);
        if (!await ConfirmAsync("Передать подключение?", "Ссылка содержит пароль подключения и VK-хеши. Передавайте её только доверенному получателю. Настройки прокси и транспорта в ссылку не входят.", toFile ? "Выбрать файл" : "Копировать")) return;
        if (toFile)
        {
            var picker = SavePicker("Connections", $"TARVIS-profile-{profiles.SelectedSlot + 1}");
            picker.FileTypeChoices.Add("Подключение TARVIS", new List<string> { ".wdtt" });
            var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync());
            if (file == null) return;
            await LocalDocuments.WriteAsync(file.Path, link, overwrite: true);
            ShowSuccess("Файл подключения сохранён в выбранную папку.");
        }
        else
        {
            var data = new DataPackage(); data.SetText(link);
            if (!Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
                throw new ProfileEditException("Буфер обмена недоступен. Повторите копирование.");
            ShowSuccess("Ссылка скопирована. История и синхронизация буфера для этой записи отключены.");
        }
    }

    private readonly Queue<AppActivationArguments> activationQueue = new();
    private readonly Dictionary<string, string> appliedReturnDocuments = new(StringComparer.Ordinal);
    private void RememberReturnedDocument(string link, string binding)
    {
        if (appliedReturnDocuments.Count >= 16) appliedReturnDocuments.Clear();
        appliedReturnDocuments[RemoteDocuments.DocumentLink(link).AbsoluteUri] = binding;
    }
    private bool processingActivations;
    public void AcceptActivation(AppActivationArguments args)
    {
        WindowAttention.Show(this);
        if (args.Data is ILaunchActivatedEventArgs launch && string.IsNullOrWhiteSpace(LaunchInput(launch.Arguments))) return;
        // An activation can arrive while a read or dialog is finishing. Keep
        // it for serial processing instead of asking the user to repeat it.
        if (activationQueue.Count >= 8) { notice.Text = "Ссылки уже ожидают обработки. Дождитесь завершения текущего действия."; return; }
        activationQueue.Enqueue(args);
        _ = DrainActivationsAsync();
    }
    private async Task DrainActivationsAsync()
    {
        if (processingActivations || busy || closing) return;
        processingActivations = true;
        try
        {
            while (!busy && !closing && activationQueue.TryDequeue(out var args))
                await RunAsync(() => ProcessActivationAsync(args), "Импортировать файл или ссылку");
        }
        finally { processingActivations = false; }
    }
    private async Task ProcessActivationAsync(AppActivationArguments args)
    {
        string? sourceName = null;
        string? value = args.Data switch
        {
            IProtocolActivatedEventArgs protocol => protocol.Uri.OriginalString,
            ILaunchActivatedEventArgs launch => LaunchInput(launch.Arguments),
            _ => null
        };
        if (args.Data is IFileActivatedEventArgs file && file.Files.FirstOrDefault() is Windows.Storage.StorageFile selected)
        { value = await ReadImportFileAsync(selected.Path); sourceName = Path.GetFileName(selected.Path); }
        else if (!string.IsNullOrWhiteSpace(value) && !value.Contains("wdtt://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string path = value.Trim().Trim('"');
            if (!path.EndsWith(".wdtt", StringComparison.OrdinalIgnoreCase)) return;
            value = await ReadImportFileAsync(path);
            sourceName = Path.GetFileName(path);
        }
        if (string.IsNullOrWhiteSpace(value)) return;
        if (value.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            value.TrimStart().StartsWith("wdtt://return", StringComparison.OrdinalIgnoreCase))
        {
            await WaitForActivationSurfaceAsync();
            string document = RemoteDocuments.ActivationDocument(value).AbsoluteUri;
            if (appliedReturnDocuments.TryGetValue(document, out string? appliedBinding) &&
                profiles.Profiles.Any(p => p.Managed && p.Binding == appliedBinding && p.Connection.Hashes.Length > 0))
            { ShowSuccess("Этот результат уже сохранён в своём профиле. Можно подключаться."); return; }
            if (value.TrimStart().StartsWith("wdtt://return", StringComparison.OrdinalIgnoreCase) && await TryCompleteReturnedActionAsync(value)) return;
            await ReceiveManagedAsync(document); return;
        }
        StageDocument(value, sourceName); NavigateTo(pendingDocument!.Section);
        await RevealTargetAsync(pendingDocument.Destination == ImportDestination.ServerRestore ? pendingBackupCard : import);
    }
    private async Task WaitForActivationSurfaceAsync()
    {
        // При холодном запуске протокол приходит раньше Loaded/XamlRoot.
        // Подтверждение нельзя показывать до готовности поверхности окна.
        var root = (FrameworkElement)Content;
        if (root.IsLoaded) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Loaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        root.Loaded += Loaded;
        try { if (!root.IsLoaded) await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { root.Loaded -= Loaded; }
    }
    private static Task<string> ReadImportFileAsync(string path) => LocalDocuments.ReadAsync(path);

    // Unpackaged AppLifecycle launch arguments contain the executable as well.
    // Parse Windows quoting for both cold launches and redirected activations;
    // the receiving process's Environment arguments would lose the latter.
    private static string? LaunchInput(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        if (commandLine.Length > ConnectionLink.MaxInputChars + 4096) throw new FormatException();
        nint arguments = CommandLineToArgvW(commandLine.Trim(), out int count);
        if (arguments == 0) throw new FormatException();
        try
        {
            if (count is < 1 or > 2) throw new FormatException();
            string first = Marshal.PtrToStringUni(Marshal.ReadIntPtr(arguments)) ?? "";
            bool executable = string.Equals(Path.GetFileName(first), Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
            if (count == 1) return executable ? null : first;
            if (!executable) throw new FormatException();
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(arguments, IntPtr.Size));
        }
        finally { LocalFree(arguments); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}

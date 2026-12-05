using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ListView serverBackups = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 };
    private readonly TextBlock backupStatus = Paragraph("Обновите список резервных копий.");
    private AdminBackupStatus? backupReply;
    private void ClearBackupView()
    {
        backupReply = null; serverBackups.ItemsSource = null;
        backupStatus.Text = "Обновите список резервных копий.";
    }
    private async Task<AdminServerSettings> ReadServerSettingsAsync(ServerAccess target) =>
        (await ServerCallAsync(target, AdminOperation.List())).Settings ?? throw new ProfileEditException("Сервер не вернул настройки. Проверьте его версию.");
    private async Task ShowServerSettingsAsync()
    {
        var target = ServerTarget(); var settings = await ReadServerSettingsAsync(target);
        await Dialog("Настройки и трафик", ServerSettingsInformation(settings, target), preferredWidth: 640).ShowAsync();
    }
    private async Task EditServerSettingsAsync()
    {
        var target = ServerTarget(); var current = await ReadServerSettingsAsync(target);
        var dns = new TextBox { Header = "DNS (до четырёх адресов через запятую)", Text = current.Dns, MaxLength = 300 };
        Help(dns, "DNS, выдаваемые сервером клиентам. Укажите до четырёх адресов через запятую. Это отдельная настройка от DNS выбранного локального профиля Windows.");
        var limit = new TextBox { Header = "Лимит клиентов: 1..500", Text = current.Limit.ToString(CultureInfo.InvariantCulture) };
        var ports = new TextBox { Header = "Порты новых ссылок: DTLS,WG,LOCAL", Text = current.Ports };
        var host = new TextBox { Header = "Публичный домен или IPv4; auto — определять автоматически", Text = current.PublicHost, MaxLength = 253 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph($"Сервер: {target.Host}:{target.Port}\nЭти порты используются в новых ссылках. Порты работающей службы и существующих клиентов не меняются."));
        panel.Children.Add(FormSection("Работа сервера", "DNS и лимит клиентов обязательны. Меняйте их только для своего сервера.", dns, limit));
        panel.Children.Add(FormSection("Новые подключения", "Используется при выдаче новых ссылок; действующие подключения не меняются. auto определяет внешний адрес автоматически.", host, ports));
        var dialog = ClientDialog("Сохранить настройки сервера?", panel, "Сохранить на сервере");
        AdminOperation? operation = null;
        ValidateForm(dialog, () => operation = AdminOperation.Settings(dns.Text, MaintenanceNumber(limit.Text, 1, 500, "Лимит клиентов"), ports.Text, host.Text, current.Revision));
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await AfterServerMutationAsync(await ServerCallAsync(target, operation!), target);
    }
    private async Task ServerMaintenanceAsync(string name)
    {
        var target = ServerTarget();
        string effects = name switch
        {
            "cleanup-expired" => "Будут удалены истёкшие клиенты, у которых закончился срок хранения записи. Их устройства будут отключены. Восстановление требует резервной копии.",
            "cleanup-orphans" => "Будут удалены устройства, которые больше не принадлежат клиентам или владельцу сервера.",
            "reset-traffic" => "Счётчики трафика владельца и всех клиентов будут обнулены. Вернуть прежние значения этой командой нельзя.",
            "refresh-public-ip" => "Сервер повторно определит свой внешний IPv4. Явно заданный публичный адрес останется приоритетным.",
            _ => "Перезапуск прервёт подключения всех клиентов. Если SSH идёт через этот VPN, связь также прервётся. После операции обновите состояние вручную."
        };
        if (!await ConfirmAsync("Выполнить обслуживание сервера?", $"Сервер: {target.Host}:{target.Port}\n{effects}", "Выполнить")) return;
        var result = await ServerCallAsync(target, AdminOperation.Maintenance(name));
        if (name == "restart") { ClearServerView(); notice.Text = result.Summary(target); }
        else await AfterServerMutationAsync(result, target);
    }
    private async Task RefreshBackupsAsync()
    {
        var target = ServerTarget(); ClearBackupView();
        var reply = await ServerCallAsync(target, AdminOperation.Backups()); PresentBackups(reply); ShowSuccess("Список резервных копий обновлён.");
    }
    private void PresentBackups(AdminReply reply)
    {
        backupReply = reply.Backups ?? throw new InvalidDataException();
        string? selectedId = (serverBackups.SelectedItem as ServerBackupRow)?.Copy.Id;
        backupStatus.Text = backupReply.Describe();
        var rows = backupReply.Copies.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new ServerBackupRow { Copy = x }).ToArray();
        serverBackups.ItemsSource = rows;
        if (selectedId != null) serverBackups.SelectedItem = rows.FirstOrDefault(x => x.Copy.Id == selectedId);
    }
    private AdminBackupInfo SelectedBackup() => backupReply != null && serverBackups.SelectedItem is ServerBackupRow row &&
        backupReply.Copies.Any(x => x.Id == row.Copy.Id) ? row.Copy : throw new ProfileEditException("Обновите список и выберите резервную копию.");
    private async Task ConfigureBackupsAsync()
    {
        var target = ServerTarget(); var status = (await ServerCallAsync(target, AdminOperation.Backups())).Backups!;
        var enabled = new CheckBox { Content = "Создавать копии по расписанию", IsChecked = status.Enabled };
        var hours = new TextBox { Header = "Интервал в часах: 6..168", Text = status.Hours.ToString(CultureInfo.InvariantCulture) };
        var retention = new TextBox { Header = "Хранить копий: 2..90", Text = status.Retention.ToString(CultureInfo.InvariantCulture) };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph($"Сервер: {target.Host}:{target.Port}\nПри включении сервер может сразу создать первую копию. При создании новых копий старые удаляются по заданному лимиту хранения."));
        panel.Children.Add(enabled);
        var schedule = FormSection("Расписание и хранение", "Оба значения обязательны при включённом расписании. Лимит не удаляет последнюю исправную копию вручную.", FormColumns(hours, retention));
        void ScheduleVisibility() => schedule.Visibility = enabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        enabled.Checked += (_, _) => ScheduleVisibility(); enabled.Unchecked += (_, _) => ScheduleVisibility(); ScheduleVisibility(); panel.Children.Add(schedule);
        var dialog = Dialog("Изменить резервное копирование?", panel, "Применить"); AdminOperation? operation = null;
        ValidateForm(dialog, () => operation = AdminOperation.ConfigureBackups(enabled.IsChecked == true,
            enabled.IsChecked == true ? MaintenanceNumber(hours.Text, 6, 168, "Интервал резервного копирования в часах") : status.Hours,
            enabled.IsChecked == true ? MaintenanceNumber(retention.Text, 2, 90, "Количество сохраняемых копий") : status.Retention));
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var result = await ServerCallAsync(target, operation!);
        PresentBackups(result); ShowSuccess("Сервер подтвердил настройки резервного копирования.");
    }
    private async Task CreateBackupAsync()
    {
        var target = ServerTarget();
        if (!await ConfirmAsync("Создать резервную копию?", $"Сервер: {target.Host}:{target.Port}\nКопия сохранит базу клиентов, ключи WireGuard и доступные настройки. Старые копии сверх лимита хранения могут быть удалены.", "Создать")) return;
        var result = await ServerCallAsync(target, AdminOperation.CreateBackup()); PresentBackups(result);
        ShowSuccess("Резервная копия создана и проверена сервером.");
    }
    private async Task VerifyBackupAsync()
    {
        var target = ServerTarget(); var copy = SelectedBackup();
        var result = await ServerCallAsync(target, AdminOperation.StoredBackup("backup-verify", copy.Id));
        await Dialog("Проверка резервной копии", InformationView(result.Backup!.Describe()), preferredWidth: 640).ShowAsync();
    }
    private async Task DeleteBackupAsync()
    {
        var target = ServerTarget(); var copy = SelectedBackup();
        if (copy.Valid && backupReply!.Valid <= 1) throw new ProfileEditException("Последнюю исправную копию удалять нельзя. Сначала создайте ещё одну копию.");
        if (!await ConfirmAsync("Удалить резервную копию с сервера?", $"Сервер: {target.Host}:{target.Port}\n{copy.Describe()}\nУдаление необратимо. Работающая база сервера не меняется.", "Удалить копию")) return;
        PresentBackups(await ServerCallAsync(target, AdminOperation.StoredBackup("backup-delete", copy.Id)));
        ShowSuccess("Резервная копия удалена с сервера.");
    }
    private async Task ExportBackupAsync()
    {
        var target = ServerTarget(); var copy = SelectedBackup();
        if (!copy.Valid) throw new ProfileEditException("Выберите исправную копию или повторите проверку на сервере.");
        var password = new SecretBox { Header = "Пароль файла (8..4096 символов)", MaxLength = 4096 };
        var repeat = new SecretBox { Header = "Повторите пароль", MaxLength = 4096 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph($"Сервер: {target.Host}:{target.Port}\n{copy.Id}\nФайл содержит базу, пароли и закрытые ключи сервера. Он будет зашифрован и совместим с Android. Сохраните пароль отдельно."));
        panel.Children.Add(FormSection("Шифрование файла", "Оба поля обязательны: придумайте пароль от 8 символов и повторите его. Сохраните пароль отдельно от файла.", password, repeat)); char[] chars = [];
        try
        {
            var dialog = Dialog("Скачать резервную копию", panel, "Выбрать файл");
            ValidateForm(dialog, () => { if (password.Password.Length < 8 || password.Password != repeat.Password) throw new ProfileEditException("Пароли должны совпадать и содержать не менее 8 символов."); });
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            chars = password.Password.ToCharArray(); password.Password = repeat.Password = "";
            var picker = SavePicker("Backups", "TARVIS-backup-" + copy.Id);
            picker.FileTypeChoices.Add("Зашифрованная копия TARVIS", new List<string> { ".wdtt" });
            var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync()); if (file == null) return;
            var result = await ServerCallAsync(target, AdminOperation.StoredBackup("backup-export", copy.Id));
            string encrypted = await Task.Run(() => result.Snapshot!.Encrypt(target.Host, chars));
            await LocalDocuments.WriteAsync(file.Path, encrypted, overwrite: true);
            ShowSuccess("Зашифрованная резервная копия сохранена.");
        }
        finally { password.Password = repeat.Password = ""; CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan())); }
    }
    private static int MaintenanceNumber(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
        ? n : throw new ProfileEditException("Укажите целое число в допустимом диапазоне.");
    private static int MaintenanceNumber(string value, int min, int max, string field) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
            ? n : throw new ProfileEditException($"{field}: введите целое число от {min} до {max}.");
}

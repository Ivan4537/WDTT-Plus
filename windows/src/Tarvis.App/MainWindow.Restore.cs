using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task RestoreStoredBackupAsync()
    {
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения локального профиля.");
        var access = ServerTarget(); var copy = SelectedBackup();
        if (!copy.Valid) throw new ProfileEditException("Сначала выберите и проверьте исправную резервную копию.");
        using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
        try
        {
            var restore = new ServerRestore(new SshDeployTransport(), admin);
            notice.Text = "Проверяю копию и текущие данные сервера. Замены ещё нет…";
            var plan = await restore.PrepareStoredAsync(access, copy.Id, cancel.Token);
            await ConfirmRestoreAsync(restore, access, plan, cancel.Token);
        }
        finally { serverCancellation = null; }
    }
    private async Task RestoreBackupFileAsync()
    {
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения локального профиля.");
        var picker = OpenPicker("Backups"); picker.FileTypeFilter.Add(".wdtt");
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync()); if (file == null) return;
        string document = await LocalDocuments.ReadAsync(file.Path);
        var prepared = ImportDocument.Parse(document);
        if (prepared.Destination != ImportDestination.ServerRestore) throw new ProfileEditException("Нужна зашифрованная полная копия сервера .wdtt. Ссылки подключения, записи клиентов и открытый JSON здесь не восстанавливаются.");
        StageDocument(document, Path.GetFileName(file.Path));
        await RestorePendingBackupAsync();
    }
    private async Task<ServerAccess?> ChooseRestoreTargetAsync()
    {
        if (!vaultAvailable) throw new ProfileEditException("Сначала восстановите доступ к хранилищу профилей.");
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения локального профиля. Открытая копия останется доступной.");
        var choices = ServerImportTarget.Choices(profiles);
        if (choices.Count == 0) throw new ProfileEditException("Для восстановления нужен обычный профиль с SSH-доступом. Освободите один локальный профиль через его действия; открытая копия останется доступной.");
        var selected = choices.FirstOrDefault(x => x.Slot == profiles.SelectedSlot && x.HasAccess) ?? choices.FirstOrDefault(x => x.HasAccess) ?? choices[0];
        var destination = new ComboBox { Header = "Сервер для восстановления", ItemsSource = choices, SelectedItem = selected, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph("Выберите сервер, данные которого нужно восстановить. При необходимости сначала сохраните его SSH-доступ. Файл не заменяет локальное VPN-подключение."));
        panel.Children.Add(destination);
        if (await Dialog("Куда восстановить копию?", panel, "Продолжить").ShowAsync() != ContentDialogResult.Primary) return null;
        if (destination.SelectedItem is not ServerImportTarget target) return null;
        if (target.Slot != profiles.SelectedSlot) await SelectSlotAsync(target.Slot);
        if (profiles.SelectedSlot != target.Slot) return null;
        if (profiles.Profiles[target.Slot].Server == null) await ConfigureServerAsync();
        if (profiles.Profiles[target.Slot].Server == null)
        { notice.Text = "SSH-доступ не сохранён. Открытая копия остаётся доступной; сервер не менялся."; return null; }
        return ServerTarget();
    }
    private async Task RestorePendingBackupAsync()
    {
        var prepared = pendingDocument;
        if (prepared?.Destination != ImportDestination.ServerRestore) throw new ProfileEditException("Сначала откройте зашифрованную копию сервера .wdtt.");
        var access = await ChooseRestoreTargetAsync(); if (access == null) return;
        var secret = new SecretBox { Header = "Пароль файла резервной копии", MaxLength = 4096 }; char[] password = [];
        try
        {
            if (await Dialog("Открыть резервную копию", secret, "Проверить").ShowAsync() != ContentDialogResult.Primary) return;
            password = secret.Password.ToCharArray(); secret.Password = "";
            var snapshot = await Task.Run(() => AdminBackupSnapshot.ImportEncrypted(prepared.Content, password));
            using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
            try
            {
                var restore = new ServerRestore(new SshDeployTransport(), admin);
                notice.Text = "Файл проверен. Готовлю план восстановления сервера…";
                var plan = await restore.PrepareAsync(access, snapshot, cancel.Token);
                if (await ConfirmRestoreAsync(restore, access, plan, cancel.Token) && ReferenceEquals(pendingDocument, prepared)) ClearPendingDocument();
            }
            finally { serverCancellation = null; }
        }
        finally { secret.Password = ""; CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(password.AsSpan())); }
    }
    private async Task<bool> ConfirmRestoreAsync(ServerRestore restore, ServerAccess access, ServerRestorePlan plan, CancellationToken token)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph($"Сервер: {access.Host}:{access.Port}\n" + plan.Describe()));
        var word = new TextBox { Header = "Для подтверждения введите ВОССТАНОВИТЬ", MaxLength = 20 }; panel.Children.Add(word);
        var dialog = Dialog("План восстановления", new ScrollViewer { Content = panel, MaxHeight = 520 }, "Восстановить сервер");
        ValidateForm(dialog, () => { if (word.Text != "ВОССТАНОВИТЬ") throw new ProfileEditException("Введите ВОССТАНОВИТЬ точно, чтобы подтвердить замену данных сервера."); });
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        { notice.Text = "Восстановление отменено. Данные сервера не менялись."; return false; }
        token.ThrowIfCancellationRequested();
        int slot = profiles.SelectedSlot;
        notice.Text = "Создаю страховочную копию и восстанавливаю сервер. Подключения временно прервутся…";
        try
        {
            await serverMutations.RunAsync(async () =>
            {
                var result = await restore.ApplyAsync(access, plan, plan.Digest, token);
                ServerRestore.SaveAccess(vault, slot, access, result);
                return true;
            });
            profiles = vault.Load(); RefreshProfiles();
            notice.Text = "Сервер восстановлен и проверен. Главный пароль SSH-профиля обновлён; полная страховочная копия сохранена на сервере. Подключение владельца при необходимости обновите отдельно.";
        }
        finally { ClearServerView(); }
        return true;
    }
}

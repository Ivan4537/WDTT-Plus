using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed partial class AdminCommands
{
    private async Task<int?> RunRestoreAsync(string[] args, int slot, CancellationToken token)
    {
        bool file = args[2] is "backup-file-preview" or "backup-file-restore";
        bool apply = args[2] is "backup-restore" or "backup-file-restore";
        if (!file && args[2] is not ("backup-restore-preview" or "backup-restore")) return null;
        string expected = "";
        if (file)
        {
            if (apply && args is [_, _, _, _, "--password-stdin", "--expected", _, "--confirm"]) expected = args[6];
            else if (apply || args is not [_, _, _, _, "--password-stdin"]) throw new ArgumentException();
        }
        else
        {
            if (apply && args is [_, _, _, _, "--expected", _, "--confirm"]) expected = args[5];
            else if (apply || args.Length != 4) throw new ArgumentException();
            AdminOperation.ValidateBackupId(args[3]);
        }
        if (apply && !Regex.IsMatch(expected, @"\A[0-9a-f]{64}\z")) throw new ArgumentException();
        AdminBackupSnapshot? snapshot = null; char[] password = [];
        try
        {
            if (file)
            {
                string encrypted = await LocalDocuments.ReadAsync(args[3], token);
                password = (await LocalDocuments.ReadTextAsync(input, 4096, true, token)).ToCharArray();
                snapshot = AdminBackupSnapshot.ImportEncrypted(encrypted, password);
            }
            var saved = vault.Load();
            if (saved.Profiles[slot].Managed) throw new ArgumentException();
            var access = saved.Profiles[slot].Server ?? throw new ProfileEditException("Сначала сохраните SSH-доступ для этого профиля.");
            var restore = new ServerRestore(deployTransport ?? new SshDeployTransport(), client);
            var plan = snapshot == null ? await restore.PrepareStoredAsync(access, args[3], token) : await restore.PrepareAsync(access, snapshot, token);
            await output.WriteLineAsync(plan.Describe());
            await output.WriteLineAsync("Отпечаток плана: " + plan.Digest);
            if (!apply) { await output.WriteLineAsync("Предварительная проверка завершена; данные сервера не менялись."); return 0; }
            var result = await restore.ApplyAsync(access, plan, expected, token);
            ServerRestore.SaveAccess(vault, slot, access, result);
            await output.WriteLineAsync("Сервер восстановлен и проверен. Главный пароль обновлён в локальном SSH-профиле. Полная страховочная копия сохранена на сервере.");
            return 0;
        }
        finally { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(password.AsSpan())); }
    }
}

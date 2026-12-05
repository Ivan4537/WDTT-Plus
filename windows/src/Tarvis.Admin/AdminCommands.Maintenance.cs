using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed partial class AdminCommands
{
    private async Task<int?> RunMaintenanceAsync(string[] args, int slot, CancellationToken token)
    {
        string action = args[2], path = ""; bool overwrite = false;
        AdminOperation operation;
        switch (action)
        {
            case "settings": case "traffic":
                if (args.Length != 3) throw new ArgumentException();
                operation = AdminOperation.List(); break;
            case "settings-set":
                if (args is not [_, _, _, _, _, _, _, "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.Settings(args[3], ParseInteger(args[4]), args[5], args[6]); break;
            case "cleanup-expired": case "cleanup-orphans": case "reset-traffic": case "refresh-public-ip": case "restart":
                if (args is not [_, _, _, "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.Maintenance(action); break;
            case "backup-configure":
                if (args is not [_, _, _, "on" or "off", _, _, "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.ConfigureBackups(args[3] == "on", ParseInteger(args[4]), ParseInteger(args[5])); break;
            case "backup-create":
                if (args is not [_, _, _, "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.CreateBackup(); break;
            case "backup-verify":
                if (args.Length != 4) throw new ArgumentException();
                operation = AdminOperation.StoredBackup(action, args[3]); break;
            case "backup-delete":
                if (args is not [_, _, _, _, "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.StoredBackup(action, args[3]); break;
            case "backup-export":
                if (args is not [_, _, _, _, _, "--password-stdin"] && args is not [_, _, _, _, _, "--password-stdin", "--overwrite"]) throw new ArgumentException();
                operation = AdminOperation.StoredBackup(action, args[3]);
                path = Path.GetFullPath(args[4]); overwrite = args.Length == 7;
                if (!overwrite && File.Exists(path)) throw new IOException(); break;
            default: return null;
        }
        char[] password = [];
        try
        {
            if (action == "backup-export")
            {
                password = (await LocalDocuments.ReadTextAsync(input, 4096, true, token)).ToCharArray();
                if (password.Length < 8) throw new ArgumentException();
            }
            var stored = vault.Load();
            if (stored.Profiles[slot].Managed) throw new ArgumentException();
            var target = stored.Profiles[slot].Server ?? throw new ProfileEditException("Сначала сохраните SSH-доступ для этого профиля.");
            var result = await client.RunAsync(target, operation, token);
            if (action == "backup-export")
            {
                string encrypted = result.Snapshot!.Encrypt(target.Host, password);
                await LocalDocuments.WriteAsync(path, encrypted, overwrite, token);
                await output.WriteLineAsync("Зашифрованная резервная копия сохранена в формате TARVIS, совместимом с Android.");
            }
            else if (action is "settings" or "traffic")
            {
                var settings = result.Settings ?? throw new ProfileEditException("Сервер не вернул сведения о настройках. Проверьте версию сервера.");
                await output.WriteLineAsync(action == "traffic" ? settings.Traffic : settings.Describe(target));
            }
            else
            {
                if (result.Backups != null || result.Backup != null || result.RestartRequested) await output.WriteLineAsync(result.Summary(target));
                if (result.Backups != null && result.Backup != null) await output.WriteLineAsync(result.Backup.Describe());
                if (operation.Mutating && !result.RestartRequested) await output.WriteLineAsync("Сервер подтвердил выполнение операции." +
                    (result.RestartRequired ? " Требуется перезапуск сервера." : ""));
            }
            return 0;
        }
        finally { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(password.AsSpan())); }
    }
    private static int ParseInteger(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : throw new ArgumentException();
}

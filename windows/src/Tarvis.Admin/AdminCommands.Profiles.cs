using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed partial class AdminCommands
{
    private async Task<int?> RunProfilesAsync(string[] args, int slot, CancellationToken token)
    {
        string action = args[2];
        if (action is not ("history" or "state-export" or "state-import" or "owner" or "owner-set" or "owner-preview" or "owner-apply")) return null;
        AdminOperation? operation = null; AdminClientState? state = null; string path = ""; bool overwrite = false;
        int workers = 0;
        switch (action)
        {
            case "owner": if (args.Length != 3) throw new ArgumentException(); operation = AdminOperation.List(); break;
            case "owner-preview": case "owner-apply":
                if (action == "owner-preview" ? args.Length != 6 : args is not [_, _, _, _, _, _, "--confirm"])
                    throw new ArgumentException();
                if (!int.TryParse(args[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out workers)) throw new ArgumentException();
                AdminOwnerProfile.ValidateLocalOptions(args[3], workers, args[5]);
                operation = AdminOperation.List(); break;
            case "owner-set":
                if (args is not [_, _, _, "--stdin", "--confirm"]) throw new ArgumentException();
                operation = AdminOperation.UpdateOwner(await LocalDocuments.ReadTextAsync(input, 16384, false, token)); break;
            case "history": if (args.Length != 4) throw new ArgumentException(); break;
            case "state-export":
                if (args is not [_, _, _, _, _, "--include-secrets"] && args is not [_, _, _, _, _, "--include-secrets", "--overwrite"]) throw new ArgumentException();
                path = Path.GetFullPath(args[4]); overwrite = args.Length == 7;
                if (!overwrite && File.Exists(path)) throw new IOException(); break;
            case "state-import":
                if (args is not [_, _, _, _, _, "--confirm"]) throw new ArgumentException();
                state = AdminClientState.Parse(await LocalDocuments.ReadAsync(args[4], token));
                break;
        }
        var store = vault.Load(); if (store.Profiles[slot].Managed) throw new ArgumentException();
        var target = store.Profiles[slot].Server ?? throw new ProfileEditException("Сначала сохраните SSH-доступ для этого профиля.");
        if (state != null) AdminOperation.ImportClientState(state).ValidateRequestSize(target.MainPassword);
        if (operation == null)
        {
            var list = await client.RunAsync(target, AdminOperation.List(), token);
            var matches = list.Clients.Where(x => x.Label == args[3]).ToArray();
            if (matches.Length != 1) throw new ProfileEditException("Нужно единственное точное совпадение названия клиента.");
            if (state != null && state.Password != matches[0].Password) throw new ProfileEditException("Состояние относится к другому клиенту. Пароль должен совпадать с записью на сервере.");
            operation = state != null ? AdminOperation.ImportClientState(state) : AdminOperation.Client(action == "history" ? "details" : "export-client-state", matches[0].Password);
        }
        var result = await client.RunAsync(target, operation, token);
        switch (action)
        {
            case "owner-preview": case "owner-apply":
                var owner = result.Owner ?? throw new ProfileEditException("Сервер не вернул профиль владельца. Проверьте его версию.");
                var candidate = owner.PrepareLocal(store, slot, args[3], workers, args[5]);
                string preview = owner.DescribeLocal(candidate, slot, args[5]);
                // Save before claiming success. The vault's revision check
                // refuses a concurrent local edit made during the SSH call.
                if (action == "owner-apply") { token.ThrowIfCancellationRequested(); vault.Save(candidate); }
                await output.WriteLineAsync(preview);
                await output.WriteLineAsync(action == "owner-apply" ? "Профиль владельца применён к локальному подключению." : "Предварительный просмотр. Локальные профили не изменены.");
                break;
            case "state-export":
                await LocalDocuments.WriteAsync(path, result.ClientState!.Json, overwrite, token);
                await output.WriteLineAsync("Состояние клиента сохранено: пароль, счётчики и история устройств. Файл не зашифрован; храните его отдельно от общедоступных файлов."); break;
            case "state-import": await output.WriteLineAsync("Сервер подтвердил перенос статистики и истории. Текущая привязка устройства не переносится."); break;
            case "history": await output.WriteLineAsync(result.DescribeHistory(result.Client!, target)); break;
            default:
                await output.WriteLineAsync((result.Owner ?? throw new ProfileEditException("Сервер не вернул профиль владельца. Проверьте его версию.")).Describe(target));
                if (action == "owner-set") await output.WriteLineAsync("Сервер подтвердил сохранение профиля владельца."); break;
        }
        return 0;
    }
}

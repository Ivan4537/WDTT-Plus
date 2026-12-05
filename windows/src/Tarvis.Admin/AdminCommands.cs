using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public sealed partial class AdminCommands(IProfileVault vault, AdminClient client, TextReader input, TextWriter output, TextWriter errors, IDeployTransport? deployTransport = null)
{
    public const string Help = """
        Управление существующим Linux wdtt-server через SSH:
          server-config N --stdin                       сохранить JSON доступа из stdin
          server-forget N --confirm                     удалить только локальный SSH-доступ
          server N list | backups                       список клиентов / состояние копий
          server N details "Название"                   сведения о клиенте
          server N create "Название" ДНИ --confirm      создать клиента (0..365, 0 = бессрочно)
          server N delete|unbind|activate|deactivate "Название" --confirm
          server N rename|expiry|ports "Название" ЗНАЧЕНИЕ --confirm
          server N hash|password "Название" --stdin --confirm
          server N export "Название" ФАЙЛ --include-secrets [--overwrite]
          server N import ФАЙЛ DTLS,WG,LOCAL --confirm
          server N history "Название"                   устройство, история и трафик
          server N state-export "Название" ФАЙЛ --include-secrets [--overwrite]
          server N state-import "Название" ФАЙЛ --confirm
          server N owner                                профиль владельца и его трафик
          server N owner-set --stdin --confirm           JSON изменяемых полей владельца
          server N owner-preview АДРЕС ПОТОКИ main|secondary
          server N owner-apply АДРЕС ПОТОКИ main|secondary --confirm
          server N settings | traffic                   настройки / трафик сервера
          server N settings-set DNS ЛИМИТ DTLS,WG,LOCAL АДРЕС --confirm
          server N cleanup-expired|cleanup-orphans|reset-traffic|refresh-public-ip|restart --confirm
          server N backup-configure on|off ЧАСЫ КОПИИ --confirm
          server N backup-create --confirm
          server N backup-verify ID
          server N backup-delete ID --confirm
          server N backup-export ID ФАЙЛ --password-stdin [--overwrite]
          server N backup-restore-preview ID
          server N backup-restore ID --expected SHA256 --confirm
          server N backup-file-preview ФАЙЛ --password-stdin
          server N backup-file-restore ФАЙЛ --password-stdin --expected SHA256 --confirm
        АДРЕС — домен, IPv4 или auto. Лимит: 1..500; порты — для новых ссылок.
        Копии: интервал 6..168 ч, хранить 2..90; включение может создать первую копию.
        Сервер не разрешает удалять последнюю исправную копию.
        Выгрузка копии: пароль файла (8..4096 символов) одной строкой stdin; файл зашифрован.
        Восстановление: сначала preview; SHA256 — точный отпечаток показанного плана.
        Нужен совместимый сервер, установленный приложением. Данные/ключи/главный пароль заменяются;
        остановка службы, полная страховочная копия, проверка, откат; старый unit сохраняется.
        N — 1..3. Выбор клиента требует единственного точного совпадения названия.
        Профиль владельца: публичный адрес TARVIS, 9..108 потоков кратно 9,
        main — основные хеши, secondary — резервные. SSH и локальные правила сохраняются.
        Применение меняет локальное подключение; переподключение выполняется вручную.
        Пароли и ключи нельзя передавать аргументами. Изменяющие команды не повторяются.
        """;
    public async Task<int> RunAsync(string[] args, CancellationToken token = default)
    {
        try
        {
            if (args is ["server", "--help"]) { await output.WriteLineAsync(Help); return 0; }
            if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number is < 1 or > 3) throw new ArgumentException();
            int slot = number - 1;
            if (args[0] == "server-config")
            {
                if (args is not [_, _, "--stdin"]) throw new ArgumentException();
                string json = await LocalDocuments.ReadTextAsync(input, 64 * 1024, false, token);
                var access = JsonSerializer.Deserialize<ServerAccess>(json, new JsonSerializerOptions { MaxDepth = 4,
                    RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }) ?? throw new ArgumentException();
                access.Validate();
                var store = vault.Load(); if (store.Profiles[slot].Managed) throw new ArgumentException();
                store.Profiles[slot].Server = access; vault.Save(store);
                await output.WriteLineAsync("SSH-доступ сохранён в защищённом хранилище. Подключение не выполнялось."); return 0;
            }
            if (args[0] == "server-forget")
            {
                if (args is not [_, _, "--confirm"]) throw new ArgumentException();
                var store = vault.Load(); store.Profiles[slot].Server = null; vault.Save(store);
                await output.WriteLineAsync("Локальный SSH-доступ удалён."); return 0;
            }
            if (args[0] != "server" || args.Length < 3) throw new ArgumentException();
            if (await RunRestoreAsync(args, slot, token) is { } restoreCode) return restoreCode;
            if (await RunProfilesAsync(args, slot, token) is { } profilesCode) return profilesCode;
            if (await RunMaintenanceAsync(args, slot, token) is { } maintenanceCode) return maintenanceCode;
            string action = args[2]; AdminOperation? operation = null; ClientTransfer? imported = null;
            string value = "", path = ""; bool overwrite = false;
            switch (action)
            {
                case "list": case "backups":
                    if (args.Length != 3) throw new ArgumentException();
                    operation = action == "list" ? AdminOperation.List() : AdminOperation.Backups(); break;
                case "create":
                    if (args is not [_, _, _, _, _, "--confirm"] || !int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out int days)) throw new ArgumentException();
                    operation = AdminOperation.Create(args[3], days); break;
                case "import":
                    if (args is not [_, _, _, _, _, "--confirm"]) throw new ArgumentException();
                    _ = AdminOperation.Ports(args[4]);
                    imported = TransferDocuments.DecodeClient(await LocalDocuments.ReadAsync(args[3], token)); break;
                case "details": if (args.Length != 4) throw new ArgumentException(); break;
                case "delete": case "unbind": case "activate": case "deactivate":
                    if (args is not [_, _, _, _, "--confirm"]) throw new ArgumentException(); break;
                case "rename": case "expiry": case "ports":
                    if (args is not [_, _, _, _, _, "--confirm"]) throw new ArgumentException(); value = args[4]; break;
                case "hash": case "password":
                    if (args is not [_, _, _, _, "--stdin", "--confirm"]) throw new ArgumentException();
                    value = await LocalDocuments.ReadTextAsync(input, 4096, true, token); break;
                case "export":
                    if (args is not [_, _, _, _, _, "--include-secrets"] && args is not [_, _, _, _, _, "--include-secrets", "--overwrite"]) throw new ArgumentException();
                    path = Path.GetFullPath(args[4]); overwrite = args.Length == 7;
                    if (!overwrite && File.Exists(path)) throw new IOException(); break;
                default: throw new ArgumentException();
            }
            string verb = action switch { "rename" => "set-label", "expiry" => "set-expiry", "ports" => "set-ports", "hash" => "set-hash", "password" => "set-password", "export" => "details", _ => action };
            if (operation == null && imported == null) _ = AdminOperation.Client(verb, "validation-placeholder", value); // validate before connecting
            var stored = vault.Load();
            if (stored.Profiles[slot].Managed) throw new ArgumentException();
            var target = stored.Profiles[slot].Server ?? throw new ProfileEditException("Сначала сохраните SSH-доступ для этого профиля.");
            if (imported != null)
            {
                bool supported = imported.Limits.HasState && (await client.RunAsync(target, AdminOperation.List(), token)).ClientLimitsSupported;
                if (imported.Limits.HasState && !supported) throw new ProfileEditException("Сервер не поддерживает ограничения клиента. Обновите сервер перед переносом.");
                operation = AdminOperation.Import(imported, args[4], supported);
            }
            if (operation == null)
            {
                var list = await client.RunAsync(target, AdminOperation.List(), token);
                var matches = list.Clients.Where(c => c.Label == args[3]).ToArray();
                if (matches.Length != 1) throw new ProfileEditException("Нужно единственное точное совпадение названия. Обновите список; при совпадающих названиях используйте выбор в UI.");
                operation = AdminOperation.Client(verb, matches[0].Password, value);
            }
            var result = await client.RunAsync(target, operation, token);
            if (action == "export")
            {
                await LocalDocuments.WriteAsync(path, result.Client!.Export(), overwrite, token);
                await output.WriteLineAsync("Файл клиента сохранён. Он содержит пароль и хеши; передавайте его только получателю.");
            }
            else
            {
                await output.WriteLineAsync(result.Summary(target));
                if (result.Backups != null) foreach (var copy in result.Backups.Copies) await output.WriteLineAsync(copy.Describe());
                foreach (string item in result.DescribeClients(target)) await output.WriteLineAsync(item);
                if (result.Client != null) await output.WriteLineAsync(result.Describe(result.Client, target));
                if (operation.Mutating) await output.WriteLineAsync("Сервер подтвердил выполнение операции.");
            }
            return 0;
        }
        catch (AdminException error) { await errors.WriteLineAsync(error.Message); return error.Code == "uncertain" ? 4 : error.Code == "cancelled" ? 130 : 1; }
        catch (OperationCanceledException) { await errors.WriteLineAsync("Операция отменена."); return 130; }
        catch (ProfileEditException error) { await errors.WriteLineAsync(error.Message); return 2; }
        catch (Exception error) when (error is ArgumentException or FormatException or JsonException)
        { await errors.WriteLineAsync("Проверьте параметры. Справка: tarvisctl server --help"); return 2; }
        catch { await errors.WriteLineAsync("Операция не выполнена. Проверьте файл и защищённое хранилище."); return 1; }
    }
}

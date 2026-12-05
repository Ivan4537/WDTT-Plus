using System.Globalization;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

// Команды не зависят от WinUI, Console или ОС. Оболочка передаёт DPAPI и защищённый RPC.
public sealed class HeadlessCommands(IProfileVault vault, Func<RpcRequest, CancellationToken, Task<RpcResponse>> rpc,
    TextReader input, TextWriter output, TextWriter error, ManagedProfiles? managed = null)
{
    public const string Help = """
        tarvisctl status|logs|diagnostics [--json]
        tarvisctl probe [--json]              DNS/маршруты/HTTPS для VPN; HTTPS для прокси
        tarvisctl profiles [--json]           Список без секретов
        tarvisctl connect|check-hashes <1..3>  Запуск подключения или проверки хешей
        tarvisctl connect <1..3> --allow-remote-disconnect
                                           Разрешить VPN с риском разрыва RDP/WinRM
        tarvisctl disconnect                 Остановить подключение/проверку
        tarvisctl trusted-wifi <1..3> --stdin  Настройки доверенных SSID: JSON из stdin
        tarvisctl resume <1..3> [--allow-remote-disconnect]
                                           Восстановить VPN после доверенной сети
        tarvisctl watch                      Следить за службой и восстанавливать VPN
        tarvisctl select <1..3>
        tarvisctl rename <1..3> "Название"
        tarvisctl copy <источник> <назначение> --replace
        tarvisctl clear <1..3> --confirm
        tarvisctl set <1..3> <параметр> <значение>
        tarvisctl set-secret <1..3> password|hashes|proxy-user|proxy-password --stdin
        tarvisctl import <1..3> <файл|-> --replace [--source 1..3 --password-stdin]
        tarvisctl export <1..3> <файл> --include-secrets [--overwrite]
        tarvisctl managed --help             Получение, доступ и обновление профиля
        tarvisctl server --help              Администрирование через SSH

        Параметры set: host, dtls-port, wg-port, local-port, workers, mode (vpn/auto/socks5/http),
        proxy-port, sni, stream-only, experiment, fingerprint, hash-fallback,
        config-first-start, proxy-udp, proxy-auth, routing-mode (all/include/exclude),
        routing-rules (через запятую), routing-dns (IPv4 через запятую; пусто — DNS сервера).
        Перед all очистите routing-rules. Логические значения: true/false.
        Секреты принимаются одной строкой stdin; хеши разделяются запятыми.
        trusted-wifi: {"enabled":true,"ssids":["Домашняя сеть"]}; до 32 SSID,
        регистр и пробелы значимы. Действует только для системного VPN.
        watch нужен для автоматической свежей проверки управляемого профиля
        без GUI; Ctrl+C завершает наблюдение, оставляя состояние службы.
        Зашифрованные настройки Android: файл + пароль из stdin + номер исходного
        профиля (--source), если в файле несколько подключений. Переносятся только
        параметры подключения. Экспорт содержит пароль/хеши, но не все настройки.
        Код завершения: 0 — принято, 1 — ошибка, 2 — неверные параметры/отказ,
        3 — проверка подключения неполная, не пройдена или устарела, 130 — прервано.
        """;
    public async Task<int> RunAsync(string[] args, CancellationToken token = default)
    {
        try
        {
            if (args.Length == 0) args = ["status"];
            if (args.Length == 1 && args[0] is "help" or "--help" or "-h") { await output.WriteLineAsync(Help); return 0; }
            string command = args[0];
            if (command is "status" or "logs" or "diagnostics" or "probe")
            {
                bool json = args.Length == 2 && args[1] == "--json";
                Require(args.Length == 1 || json);
                var result = await rpc(new() { Operation = command == "probe" ? "probe" : "status" }, token);
                if (json) await output.WriteLineAsync(JsonSerializer.Serialize(result, PipeProtocol.Json));
                else if (!result.Ok) await error.WriteLineAsync(StatusText.Error(result.Code));
                else if (command is "diagnostics" or "probe") await output.WriteLineAsync(DiagnosticReport.Build(result.Snapshot, result.Check));
                else if (command == "logs") await output.WriteLineAsync(DiagnosticReport.Logs(result.Snapshot));
                else await output.WriteLineAsync(Describe(result.Snapshot));
                return !result.Ok ? 2 : command == "probe" && (!ConnectionDiagnostics.IsCurrent(result.Snapshot, result.Check, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
                    !ConnectionDiagnostics.Successful(result.Check!.Results)) ? 3 : 0;
            }
            if (command == "profiles")
            {
                Require(args.Length == 1 || args.Length == 2 && args[1] == "--json");
                var store = vault.Load();
                var entries = store.Profiles.Select(p => new { slot = p.Slot + 1, name = ConnectionLink.NormalizeName(p.DisplayName), selected = p.Slot == store.SelectedSlot, managed = p.Managed });
                if (args.Length == 2) await output.WriteLineAsync(JsonSerializer.Serialize(entries));
                else foreach (var item in entries) await output.WriteLineAsync($"{(item.selected ? "*" : " ")} {item.slot}\t{item.name}{(item.managed ? " [управляемый]" : "")}");
                return 0;
            }
            if (command == "watch")
            { Require(args.Length == 1); return await WatchAsync(token); }
            if (command == "resume")
            {
                bool confirmed = args.Length == 3 && args[2] == "--allow-remote-disconnect";
                Require(args.Length == 2 || confirmed); int slot = Slot(args[1]);
                var response = await rpc(new(), token);
                if (!response.Ok) return await ShowRpcAsync(response);
                if (response.Snapshot?.Slot != slot) throw new ProfileEditException("Ожидающее восстановление относится к другому профилю.");
                return await ShowRpcAsync(await TrustedNetworkResume.RestoreAsync(response.Snapshot, vault, managed, rpc, confirmed, token));
            }
            if (command == "disconnect")
            {
                Require(args.Length == 1);
                return await ShowRpcAsync(await rpc(new() { Operation = "disconnect" }, token));
            }
            if (command is "connect" or "check-hashes")
            {
                bool confirmed = command == "connect" && args.Length == 3 && args[2] == "--allow-remote-disconnect";
                Require(args.Length == 2 || confirmed); int slot = Slot(args[1]);
                var start = managed != null ? await managed.PrepareStartAsync(slot, token) : RuntimeSettings.CreateStart(vault.Load(), slot);
                start.ConfirmRemoteDisconnect = confirmed;
                return await ShowRpcAsync(await rpc(new() { Operation = command == "connect" ? "connect" : "check_hashes", Start = start }, token));
            }
            Require(command is "select" or "rename" or "copy" or "clear" or "set" or "set-secret" or "import" or "export" or "trusted-wifi");
            Require(args.Length >= 2); int target = Slot(args[1]);
            switch (command)
            {
                case "select": Require(args.Length == 2); break;
                case "rename": Require(args.Length == 3); break;
                case "copy": Require(args.Length == 4 && args[3] == "--replace"); Slot(args[2]); break;
                case "clear": Require(args.Length == 3 && args[2] == "--confirm"); break;
                case "set": Require(args.Length == 4); break;
                case "trusted-wifi": Require(args.Length == 3 && args[2] == "--stdin"); break;
                case "set-secret": Require(args.Length == 4 && args[3] == "--stdin" && args[2] is "password" or "hashes" or "proxy-user" or "proxy-password"); break;
                case "export": Require(args.Length is 4 or 5 && args[3] == "--include-secrets" && (args.Length == 4 || args[4] == "--overwrite") && args[2] != "-"); break;
                case "import": ValidateImportArgs(args); break;
            }
            var current = vault.Load(); var candidate = ProfileEdits.Clone(current);
            switch (command)
            {
                case "select": candidate.SelectedSlot = target; break;
                case "rename": candidate.Profiles[target].Name = args[2]; candidate = ProfileEdits.Replace(current, candidate.Profiles[target]); break;
                case "copy": candidate = ProfileEdits.Copy(current, target, Slot(args[2])); break;
                case "clear": candidate = ProfileEdits.Clear(current, target); break;
                case "trusted-wifi":
                    string config = await LocalDocuments.ReadTextAsync(input, 16000, false, token);
                    try { candidate.Profiles[target].TrustedNetworks = JsonSerializer.Deserialize<TrustedNetworkOptions>(config, PipeProtocol.Json) ?? throw new FormatException(); }
                    catch (JsonException) { throw new FormatException(); }
                    candidate = current.Profiles[target].Managed ? ProfileEdits.ReplaceManagedLocal(current, candidate.Profiles[target]) : ProfileEdits.Replace(current, candidate.Profiles[target]); break;
                case "set":
                    if (current.Profiles[target].Managed && args[2] is not ("workers" or "mode" or "proxy-port" or "sni" or "stream-only" or "experiment" or "fingerprint" or "hash-fallback" or "config-first-start" or "proxy-udp" or "proxy-auth"))
                        throw new ProfileEditException("Параметры подключения управляемого профиля обновляются через сервис.");
                    Set(candidate.Profiles[target], args[2], args[3]);
                    candidate = current.Profiles[target].Managed ? ProfileEdits.ReplaceManagedLocal(current, candidate.Profiles[target]) : ProfileEdits.Replace(current, candidate.Profiles[target]); break;
                case "set-secret":
                    string secret = await LocalDocuments.ReadTextAsync(input, ConnectionLink.MaxInputChars, true, token);
                    var profile = candidate.Profiles[target];
                    switch (args[2])
                    {
                        case "password": profile.Connection.Password = secret; break;
                        case "hashes": profile.Connection.Hashes = secret; break;
                        case "proxy-user": profile.Options.ProxyUsername = secret; break;
                        case "proxy-password": profile.Options.ProxyPassword = secret; break;
                    }
                    if (current.Profiles[target].Managed && args[2] is not ("proxy-user" or "proxy-password")) throw new ProfileEditException("Пароль и хеши управляемого профиля обновляются через сервис.");
                    candidate = current.Profiles[target].Managed ? ProfileEdits.ReplaceManagedLocal(current, profile) : ProfileEdits.Replace(current, profile); break;
                case "import":
                    string document = args[2] == "-" ? await LocalDocuments.ReadTextAsync(input, TransferDocuments.MaxDocumentChars, false, token) : await LocalDocuments.ReadAsync(args[2], token);
                    var kind = TransferDocuments.Identify(document);
                    ConnectionSettings connection;
                    if (kind == TransferKind.Connection) connection = ConnectionLink.Parse(document, allowMissingHashes: true);
                    else if (kind == TransferKind.AdminSettings && args.Contains("--password-stdin"))
                    {
                        char[] password = (await LocalDocuments.ReadTextAsync(input, 1024, true, token)).ToCharArray();
                        IReadOnlyList<AdminConnectionCandidate> options;
                        try { options = await Task.Run(() => AdminConnectionImport.Read(TransferDocuments.Decrypt(document, password, TransferKind.AdminSettings)), token); }
                        finally { Array.Clear(password); }
                        int sourceArg = Array.IndexOf(args, "--source");
                        if (sourceArg >= 0) connection = options.SingleOrDefault(x => x.SourceSlot == Slot(args[sourceArg + 1]))?.Connection ?? throw new FormatException();
                        else { Require(options.Count == 1); connection = options[0].Connection; }
                    }
                    else throw new FormatException();
                    candidate = ProfileEdits.ImportConnection(current, target, connection); break;
                case "export":
                    await LocalDocuments.WriteAsync(args[2], ProfileEdits.ExportConnection(current, target), args.Length == 5, token);
                    await output.WriteLineAsync("Подключение сохранено в файл. Файл содержит пароль и VK-хеши."); return 0;
            }
            token.ThrowIfCancellationRequested(); vault.Save(candidate);
            await output.WriteLineAsync("Профили сохранены. Действующее подключение не изменено."); return 0;
        }
        catch (OperationCanceledException) { await error.WriteLineAsync("Операция прервана."); return 130; }
        catch (RemoteRequestException ex) { await error.WriteLineAsync(ex.Message); return ex.Authoritative ? 2 : 1; }
        catch (ProfileEditException ex) { await error.WriteLineAsync(ex.Message); return 2; }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        { await error.WriteLineAsync("Неверная команда, параметры, файл или пароль файла. Справка: tarvisctl help"); return 2; }
        catch { await error.WriteLineAsync("Операция не выполнена. Проверьте файл, профиль, сервис и разрешённую учётную запись."); return 1; }
    }
    private async Task<int> ShowRpcAsync(RpcResponse result)
    {
        if (!result.Ok) { await error.WriteLineAsync(StatusText.Error(result.Code)); return 2; }
        await output.WriteLineAsync(Describe(result.Snapshot));
        return result.Code == "user_interaction_required" ? 2 : 0;
    }
    private async Task<int> WatchAsync(CancellationToken token)
    {
        Guid blocked = Guid.Empty;
        DateTimeOffset attempted = DateTimeOffset.MinValue;
        string last = "";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var response = await rpc(new(), token);
            if (!response.Ok) return await ShowRpcAsync(response);
            var state = response.Snapshot;
            string description = Describe(state);
            if (description != last) { await output.WriteLineAsync(description); last = description; }
            if (state?.State == "trusted_resume_required" && state.TrustedResumeTicket != Guid.Empty &&
                state.TrustedResumeTicket != blocked && DateTimeOffset.UtcNow - attempted >= TimeSpan.FromSeconds(30))
            {
                attempted = DateTimeOffset.UtcNow;
                try
                {
                    var resumed = await TrustedNetworkResume.RestoreAsync(state, vault, managed, rpc, token: token);
                    if (!resumed.Ok)
                    {
                        await error.WriteLineAsync(StatusText.Error(resumed.Code));
                        if (resumed.Code == "remote_management_active") blocked = state.TrustedResumeTicket;
                    }
                }
                catch (RemoteRequestException failure)
                { await error.WriteLineAsync(failure.Message); if (failure.Authoritative) blocked = state.TrustedResumeTicket; }
                catch (ProfileEditException failure) { await error.WriteLineAsync(failure.Message); }
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }
    private static string Describe(ServiceSnapshot? snapshot) => StatusText.State(snapshot?.State ?? "") +
        (snapshot?.Slot is >= 0 and <= 2 ? $" · профиль {snapshot.Slot + 1}" : "") +
        (snapshot?.ProxyPort is >= 1024 and <= 65535 ? $" · 127.0.0.1:{snapshot.ProxyPort}" : "") +
        string.Concat((snapshot?.HashChecks ?? []).Select(x => $"\nVK-хеш {x.Index}: {StatusText.Hash(x.State)}"));
    private static void Require(bool condition) { if (!condition) throw new ArgumentException(); }
    private static int Slot(string value) => value is "1" or "2" or "3" ? value[0] - '1' : throw new ArgumentException();
    private static void ValidateImportArgs(string[] args)
    {
        Require(args.Length >= 4 && args[3] == "--replace");
        bool source = false, password = false;
        for (int i = 4; i < args.Length; i++)
        {
            if (args[i] == "--source" && !source && i + 1 < args.Length) { Slot(args[++i]); source = true; }
            else if (args[i] == "--password-stdin" && !password) password = true;
            else throw new ArgumentException();
        }
        Require(!password || args[2] != "-");
    }
    private static void Set(Profile p, string key, string value)
    {
        int Number() => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        bool Flag() => value switch { "true" => true, "false" => false, _ => throw new ArgumentException() };
        switch (key)
        {
            case "host": p.Connection.Host = value.Trim(); break;
            case "dtls-port": p.Connection.DtlsPort = Number(); break;
            case "wg-port": p.Connection.WgPort = Number(); break;
            case "local-port": p.Connection.LocalPort = Number(); break;
            case "workers": p.Workers = Number(); break;
            case "mode": case "proxy-mode": p.Mode = value; break;
            case "proxy-port": p.ProxyPort = Number(); break;
            case "sni": p.Sni = value.Trim(); break;
            case "stream-only": p.StreamOnly = Flag(); break;
            case "experiment": p.Options.Experiment = value; break;
            case "fingerprint": p.Options.Fingerprint = value; break;
            case "hash-fallback": p.Options.HashFallback = Flag(); break;
            case "config-first-start": p.Options.ConfigFirstStart = Flag(); break;
            case "proxy-udp": p.Options.ProxyUdp = Flag(); break;
            case "proxy-auth": p.Options.ProxyAuthentication = Flag(); break;
            case "routing-mode": p.Routing.Mode = value; break;
            case "routing-rules": p.Routing.Rules = value.Length == 0 ? [] : value.Split(',').Select(x => RoutingRules.Normalize(x.Trim())).ToArray(); break;
            case "routing-dns": p.Routing.Dns = string.Join(',', value.Split(',').Select(x => x.Trim())); break;
            default: throw new ArgumentException();
        }
    }
}

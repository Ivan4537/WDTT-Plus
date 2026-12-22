using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public sealed partial class AdminClientInfo
{
    public string Password { get; init; } = "";
    public string Label { get; init; } = "";
    public string Hashes { get; init; } = "";
    public string Ports { get; init; } = "";
    public string Status { get; init; } = "";
    public long ExpiresAt { get; init; }
    public long DownBytes { get; init; }
    public long UpBytes { get; init; }
    public bool Bound { get; init; }
    public string Export() => TransferDocuments.EncodeClient(new() { Password = Password, Label = Label, Hashes = Hashes,
        ExpiresAt = ExpiresAt, Deactivated = Status == "deactivated", CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Limits = Limits });
    public override string ToString() => "AdminClientInfo [protected]";
}

public sealed partial class AdminReply
{
    public bool ClientPresenceSupported { get; private init; }
    public IReadOnlyList<AdminClientPresence> Presence { get; private init; } = [];
    public string ServerVersion { get; private init; } = "";
    public string PublicHost { get; private init; } = "";
    public string EffectivePublicHost { get; private init; } = "";
    public bool DirectionalLimitsSupported { get; private init; }
    public bool ClientLimitsSupported { get; private init; }
    public string DefaultPorts { get; private init; } = "";
    public bool RestartRequired { get; private init; }
    public IReadOnlyList<AdminClientInfo> Clients { get; private init; } = [];
    public AdminClientInfo? Client { get; private init; }
    public string BackupSummary { get; private init; } = "";
    public override string ToString() => "AdminReply [protected]";

    public static AdminReply Parse(byte[] bytes, AdminOperation operation, string mainPassword)
    {
        if (bytes.Length > operation.ResponseLimit) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException();
        if (!ok.GetBoolean())
        {
            if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() is "operation_in_progress" or "state_conflict" or "capacity_full" or "target_not_empty")
                throw new AdminException(code.GetString()!);
            // Служба systemd может уже быть active до готовности admin.sock.
            // Узнаём только точный маркер общего Go CLI, удалённый текст не выводим.
            string message = root.TryGetProperty("message", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            if (message == "главный пароль администратора не совпадает") throw new AdminException("main_password");
            if (message == "клиент с таким паролем уже существует") throw new AdminException("client_exists");
            if (message == "пароль не найден") throw new AdminException("client_missing");
            if (message == "пароль клиента не должен совпадать с главным паролем") throw new AdminException("client_owner_password");
            if (message == "новый пароль совпадает с текущим") throw new AdminException("client_password_unchanged");
            if (message is "срок импортируемого клиента уже истёк" or "срок действия клиента истёк") throw new AdminException("client_expired");
            if (message.StartsWith("no_passwords_json:", StringComparison.Ordinal)) throw new AdminException("config_missing");
            if (message.StartsWith("bad_passwords_json:", StringComparison.Ordinal)) throw new AdminException("config_invalid");
            bool unavailable = message.StartsWith("admin_socket_unavailable:", StringComparison.Ordinal);
            // Сбой ответа сокета после изменяющей команды не доказывает её отмену.
            throw new AdminException(unavailable ? (operation.Mutating ? "uncertain" : "server_unavailable") : "rejected");
        }
        if (operation.Name == "presence") return new() { Presence = ReadPresence(root) };
        root.TryGetProperty("server", out var server);
        bool limitsSupported = Number(server, "client_limits_version") >= 1;
        var clients = new List<AdminClientInfo>();
        if (root.TryGetProperty("passwords", out var passwords))
        {
            if (passwords.ValueKind != JsonValueKind.Array || passwords.GetArrayLength() > 5000) throw new InvalidDataException();
            foreach (var item in passwords.EnumerateArray()) clients.Add(ReadClient(item, mainPassword, limitsSupported));
            if (clients.Select(c => c.Password).Distinct(StringComparer.Ordinal).Count() != clients.Count) throw new InvalidDataException();
        }
        AdminClientInfo? client = root.TryGetProperty("password", out var one) ? ReadClient(one, mainPassword, limitsSupported) : null;
        if (operation.Name == "list" && server.ValueKind != JsonValueKind.Object ||
            operation.Name is "details" or "create" or "export-client-state" or "import-client-state" or "set-client-limits" && client == null) throw new InvalidDataException();
        if (operation.Name != "create" && client != null && operation.Arguments.Count >= 3 &&
            client.Password != (operation.Name == "set-password" ? operation.Arguments[^1] : operation.Arguments[2])) throw new InvalidDataException();
        var maintenance = ReadMaintenance(root, server, operation);
        var owner = ReadOwner(server);
        if (operation.Name == "update-admin-profile" && owner == null) throw new InvalidDataException();
        AdminClientState? state = null;
        if (operation.Name == "export-client-state")
            state = AdminClientState.Parse(root.GetProperty("client_state").GetRawText(), client!.Password);
        return new() { ServerVersion = Text(server, "wdtt_plus_version", 32), PublicHost = Text(server, "public_ip", 253),
            EffectivePublicHost = Text(server, "effective_public_ip", 253), ClientLimitsSupported = limitsSupported, DirectionalLimitsSupported = Number(server,"client_limits_version") >= 2, DefaultPorts = Text(server, "default_ports", 32),
            RestartRequired = Bool(root, "restart_required"), Clients = clients.AsReadOnly(), Client = client,
            ClientPresenceSupported = Number(server, "client_presence_version") == 1,
            Settings = maintenance.Settings, Backups = maintenance.Backups, Backup = maintenance.Backup,
            Snapshot = maintenance.Snapshot, BackupSummary = maintenance.Backups?.Describe() ?? maintenance.Backup?.Describe() ?? "",
            RestartRequested = operation.Name == "restart", Owner = owner, ClientState = state };
    }
    private static AdminClientInfo ReadClient(JsonElement item, string mainPassword, bool limitsSupported)
    {
        string password = Text(item, "password", 1024), label = Text(item, "label", 160), ports = Text(item, "ports", 32);
        if (password.Length == 0 || password == mainPassword || password.Any(char.IsControl)) throw new InvalidDataException();
        _ = AdminOperation.Ports(ports);
        string status = Text(item, "status", 32);
        if (status is not ("active" or "deactivated" or "expired" or "expired_retained" or "broken")) throw new InvalidDataException();
        if (limitsSupported && (!item.TryGetProperty("limits", out var requiredLimits) || requiredLimits.ValueKind != JsonValueKind.Object || !requiredLimits.TryGetProperty("revision", out _))) throw new InvalidDataException();
        return new() { Password = password, Label = label, Ports = ports, Status = status, Hashes = Text(item, "vk_hash", 4096),
            ExpiresAt = Number(item, "expires_at"), DownBytes = Number(item, "down_bytes"), UpBytes = Number(item, "up_bytes"),
            Bound = Text(item, "device_id", 256).Length > 0, History = AdminHistory.Read(item),
            DeviceId = Text(item, "device_id", 256),
            DeviceName = Text(item, "device_name", 512), LastSeen = Math.Max(Number(item, "device_last_seen"), Number(item, "connection_last_seen")),
            ConnectionState = Text(item, "connection_state", 32), ConnectionCheckedAt = Number(item, "connection_checked_at"),
            Traffic = ReadTraffic(item, "Трафик клиента"), Device = ReadDevice(item), LimitsSupported = limitsSupported,
            Limits = item.TryGetProperty("limits", out var limits) ? ClientLimits.Read(limits) : new(),
            LimitsRevision = item.TryGetProperty("limits", out limits) ? Number(limits, "revision") : 0,
            LimitEvents = ReadLimitEvents(item), PurgeAfter = Number(item, "purge_after") };
    }
    private static string Text(JsonElement item, string name, int limit)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value)) return "";
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > limit) throw new InvalidDataException();
        return value.GetString()!;
    }

    private static IReadOnlyList<AdminClientPresence> ReadPresence(JsonElement root)
    {
        if (!root.TryGetProperty("presence", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 5000)
            throw new InvalidDataException();
        var result = new List<AdminClientPresence>();
        var passwords = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            string password = Text(item, "password", 1024), state = Text(item, "connection_state", 32);
            long checkedAt = Number(item, "connection_checked_at"), seen = Number(item, "connection_last_seen");
            if (password.Length == 0 || !passwords.Add(password) || state is not ("online" or "offline") ||
                checkedAt is <= 0 or > 253402300799 || seen > 253402300799) throw new InvalidDataException();
            result.Add(new(password, Text(item, "device_id", 256), state, checkedAt, seen));
        }
        return result.AsReadOnly();
    }
    private static long Number(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value)) return 0;
        if (!value.TryGetInt64(out long n) || n < 0) throw new InvalidDataException();
        return n;
    }
    private static bool Bool(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public string Summary(ServerAccess access)
    {
        var redactor = new Redactor(Secrets(access));
        string summary = BackupSummary.Length > 0 ? BackupSummary : $"Версия сервера: {redactor.Clean(ServerVersion)}\nКлиентов: {Clients.Count}";
        if (RestartRequested) return "Сервер принял запрос перезапуска. Обновите состояние после восстановления связи; запуск сервера ещё не подтверждён.";
        return summary + (RestartRequired ? "\nСервер сообщает о необходимости перезапуска. Автоматический перезапуск не выполняется." : "");
    }
    public string Describe(AdminClientInfo client, ServerAccess access) => Describe(client, new Redactor(Secrets(access)));
    public IReadOnlyList<string> DescribeClients(ServerAccess access)
    {
        var clean = new Redactor(Secrets(access));
        return Clients.Select(client => Describe(client, clean)).ToArray();
    }
    private static string Describe(AdminClientInfo client, Redactor clean)
    {
        string status = client.Status switch { "active" => "активен", "deactivated" => "отключён", "expired" => "срок истёк", "expired_retained" => "срок истёк, запись сохранена", _ => "повреждён" };
        string expiry;
        try { expiry = client.ExpiresAt == 0 ? "без срока" : DateTimeOffset.FromUnixTimeSeconds(client.ExpiresAt).ToString("u"); }
        catch (ArgumentOutOfRangeException) { expiry = "неизвестен"; }
        return $"{clean.Clean(client.Label.Length > 0 ? client.Label : "Без имени")} · {status}\nСрок: {expiry}; устройство: {(client.Bound ? "привязано" : "не привязано")}\nПорты: {client.Ports}; принято: {DataSize.Format(client.DownBytes)}; отправлено: {DataSize.Format(client.UpBytes)}";
    }
    private IEnumerable<string> Secrets(ServerAccess access) => Clients.Append(Client).Where(c => c != null).SelectMany(c => new[] { c!.Password, c.Hashes })
        .Concat(Owner == null ? [] : new[] { Owner.Hashes, Owner.SecondaryHash })
        .Concat([access.Password, access.MainPassword, access.PrivateKey, access.Passphrase])
        .SelectMany(x => new[] { x }.Concat(x.Split(',')));
}

public sealed class AdminException(string code) : Exception(MessageFor(code))
{
    public string Code { get; } = code;
    public bool RequiresAccessReview => Code is "host_key" or "host_key_unavailable" or "authentication" or "private_key" or
        "connection" or "dns" or "connection_refused" or "network_unreachable" or "network_denied" or "timeout" or "authentication_timeout" or "ssh_protocol" or "connection_closed" or "main_password" or "sudo";
    private static string MessageFor(string code) => code switch
    {
        "host_key" => "Ключ SSH-хоста не совпал. Сверьте отпечаток через доверенную консоль сервера; соединение отклонено до отправки пароля.",
        "authentication" => "SSH-аутентификация не выполнена. Проверьте пользователя, пароль или ключ и его парольную фразу.",
        "private_key" => "Не удалось открыть закрытый SSH-ключ. Проверьте формат ключа и его парольную фразу. Вход на сервер ещё не выполнялся.",
        "dns" => "Не удалось определить IP-адрес SSH-сервера. Проверьте домен в блоке «Адрес сервера» и работу DNS на этом компьютере. Пароли ещё не проверялись.",
        "connection_refused" => "На указанном SSH-порту соединение отклонено. Проверьте SSH-порт у провайдера и запуск SSH-службы сервера. Пароли ещё не проверялись.",
        "network_unreachable" => "Нет сетевого пути к SSH-серверу. Проверьте подключение к сети и маршруты VPN на этом компьютере. Пароли ещё не проверялись.",
        "network_denied" => "Windows запретила сетевое подключение к SSH-серверу. Проверьте правила брандмауэра, VPN и сетевые политики. Неверный пароль не подтверждён.",
        "timeout" => "SSH-соединение не установлено вовремя. Проверьте доступность сервера через текущее подключение к интернету. Сохранённый SSH-доступ не изменён; неверный пароль не подтверждён.",
        "authentication_timeout" => "SSH-сервер ответил и его ключ проверен, но вход в Linux не завершился вовремя. Пароль TARVIS ещё не проверялся. Повторите действие; при повторении проверьте ограничения SSH-входа на сервере.",
        "connection_closed" => "SSH-соединение оборвалось до завершения входа. Проверьте связь и ограничения SSH на сервере. Неверный пароль не подтверждён.",
        "ssh_protocol" => "Не удалось согласовать SSH-соединение с сервером. Проверьте, что на указанном порту работает SSH, и журнал SSH в консоли провайдера. Проверку паролей завершить не удалось.",
        "host_key_unavailable" => "Не удалось получить ключ SSH-сервера. Проверьте адрес, порт и доступность SSH с этого компьютера. Пароли и команды TARVIS ещё не отправлялись.",
        "connection" => "Не удалось установить SSH-соединение. Проверьте адрес, порт и доступность сервера с этого компьютера. Неверный пароль не подтверждён.",
        "main_password" => "Вход в SSH выполнен, но TARVIS отклонил главный пароль. В блоке «Управление TARVIS» укажите текущий главный пароль этого сервера. Пароль SSH менять не нужно.",
        "sudo" => "Вход в SSH выполнен, но sudo не разрешил запуск без запроса пароля. В настройке SSH-доступа используйте root либо настройте для пользователя sudo без пароля.",
        "admin_missing" => "Вход в SSH выполнен, но /usr/local/bin/wdtt-server не найден. Проверьте выбранный сервер. Если VPN-сервер ещё не установлен, откройте «Установка сервера».",
        "command_permission" => "Вход в SSH выполнен, но Linux запретил запуск wdtt-server. Проверьте права файла /usr/local/bin/wdtt-server и права SSH-пользователя.",
        "command_failed" => "Вход в SSH выполнен, но команда управления TARVIS завершилась с ошибкой без корректного ответа. Проверьте установленную версию сервера и его журнал.",
        "command_timeout" => "Вход в SSH выполнен, но управление VPN-сервером не ответило вовремя. Проверьте состояние wdtt.service и повторите чтение состояния.",
        "command_connection" => "Вход в SSH выполнен, но соединение оборвалось при ожидании ответа TARVIS. Восстановите связь и повторите чтение состояния.",
        "empty_response" => "Вход в SSH выполнен, но команда TARVIS не вернула ответ. Проверьте установленную версию сервера и ограничения SSH-команд для пользователя.",
        "invalid_response" => "Вход в SSH выполнен, но ответ управления TARVIS не распознан. Проверьте совместимость версии сервера; посторонний вывод в SSH-оболочке тоже может мешать чтению ответа.",
        "config_missing" => "TARVIS не нашёл базу сервера в /etc/wdtt. Проверьте, что указан нужный Linux-сервер и VPN-сервер на нём установлен. Существующие данные не удаляйте.",
        "config_invalid" => "TARVIS не смог прочитать базу сервера. Проверьте состояние диска и восстановление из резервной копии; не переустанавливайте сервер с удалением данных.",
        "rejected" => "Сервер отклонил операцию. Обновите список и проверьте права и параметры.",
        "client_exists" => "Клиент с таким паролем уже есть на сервере. Существующая запись не перезаписана. Обновите список и откройте её; для отдельного клиента нужен другой пароль.",
        "client_missing" => "Клиент больше не найден на сервере. Обновите список: запись могла быть удалена другим приложением.",
        "client_owner_password" => "Пароль клиента совпадает с главным паролем сервера. Задайте отдельный пароль клиента.",
        "client_password_unchanged" => "Введён текущий пароль клиента. Чтобы изменить его, задайте новый пароль.",
        "client_expired" => "Срок действия клиента уже истёк. Откройте «Действия с клиентом → Изменить срок». Импорт и активация сами по себе не продлевают доступ.",
        "capacity_full" => "Достигнут лимит клиентов сервера. Откройте «Обслуживание → Настройки сервера» и проверьте лимит либо удалите ненужную запись. Новый клиент не создан.",
        "target_not_empty" => "У выбранного клиента уже есть устройство или статистика. Импорт истории разрешён только в пустую запись и не перезаписывает существующие данные.",
        "state_conflict" => "Настройки изменены другим клиентом. Откройте их заново и повторите нужные изменения. Эта команда данные не меняла.",
        "operation_in_progress" => "На сервере выполняется или осталось незавершённое обновление либо восстановление. Завершите его в приложении или ручном установщике и обновите состояние. Эта команда данные не меняла.",
        "server_unavailable" => "Локальное управление сервером пока недоступно. Проверьте состояние wdtt.service и повторите чтение после запуска.",
        "uncertain" => "Команда могла выполниться, но подтверждение не получено. Обновите список перед дальнейшими действиями. Автоматического повтора не было.",
        "cancelled" => "SSH-операция отменена.",
        _ => "Не удалось завершить операцию управления сервером. Откройте состояние сервера и проверьте журнал."
    };
}

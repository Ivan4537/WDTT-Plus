using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed partial class AdminOperation
{
    public int ResponseLimit => Name == "backup-export" ? 12 * 1024 * 1024 : SshAdminTransport.MaxResponseBytes;
    public TimeSpan Timeout => TimeSpan.FromSeconds(Name.StartsWith("backup-", StringComparison.Ordinal) ? 120 : 45);
    public static AdminOperation Settings(string dns, int limit, string ports, string publicHost, string expectedRevision = "")
    {
        string normalized = NormalizeDns(dns); Ports(ports);
        if (limit is < 1 or > 500) throw new ArgumentException();
        var args = new List<string> { "update-settings", "--dns", normalized, "--limit", limit.ToString(CultureInfo.InvariantCulture),
            "--ports", ports, "--public-ip", NormalizePublicHost(publicHost) };
        if (expectedRevision.Length > 0)
        {
            if (!Regex.IsMatch(expectedRevision, @"\A[0-9a-f]{64}\z")) throw new ArgumentException();
            args.Add("--expected-settings"); args.Add(expectedRevision);
        }
        return new(true, args.ToArray());
    }
    public static AdminOperation Maintenance(string name) => name switch
    {
        "cleanup-expired" or "cleanup-orphans" or "reset-traffic" or "refresh-public-ip" or "restart" => new(true, name),
        _ => throw new ArgumentException()
    };
    public static AdminOperation ConfigureBackups(bool enabled, int hours, int retention)
    {
        if (hours is < 6 or > 168 || retention is < 2 or > 90) throw new ArgumentException();
        return new(true, "backup-configure", "--enabled", enabled ? "true" : "false", "--interval-hours",
            hours.ToString(CultureInfo.InvariantCulture), "--retention", retention.ToString(CultureInfo.InvariantCulture));
    }
    public static AdminOperation CreateBackup() => new(true, "backup-create", "--reason", "manual");
    public static AdminOperation StoredBackup(string name, string id)
    {
        ValidateBackupId(id);
        return name switch
        {
            "backup-verify" or "backup-export" => new(false, name, "--id", id),
            "backup-delete" => new(true, name, "--id", id, "--confirm", "УДАЛИТЬ"),
            _ => throw new ArgumentException()
        };
    }
    internal static void ValidateBackupId(string value)
    {
        if (!Regex.IsMatch(value, "\\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{12}\\z")) throw new ArgumentException();
    }
    internal static string NormalizeDns(string value)
    {
        if (value.Length > 300) throw new ArgumentException();
        string[] parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4 || parts.Any(p => !Regex.IsMatch(p, "\\A[A-Za-z0-9.:_-]{1,64}\\z"))) throw new ArgumentException();
        return string.Join(',', parts);
    }
    internal static string NormalizePublicHost(string value)
    {
        value = value.Trim();
        if (value is "" or "-" || value.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        if (value.Length > 253 || value.Split('.').Length < 2 || value.Split('.').Any(p =>
            !Regex.IsMatch(p, "\\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\\z"))) throw new ArgumentException();
        return value;
    }
}

public sealed class AdminServerSettings
{
    public string Revision { get; init; } = "";
    public string Dns { get; init; } = "";
    public string Ports { get; init; } = "";
    public string PublicHost { get; init; } = "";
    public string EffectiveHost { get; init; } = "";
    public int Limit { get; init; }
    public long ActiveClients { get; init; }
    public long ExpiredClients { get; init; }
    public long RetainedClients { get; init; }
    public long OrphanDevices { get; init; }
    public string Traffic { get; init; } = "";
    public string Describe(ServerAccess access) => AdminPresentation.CleanLines(new Redactor([access.MainPassword, access.Password, access.Passphrase, access.PrivateKey]),
        $"DNS: {Dns}\nПорты для новых ссылок: {Ports}\nПубличный адрес: {PublicHost}; текущий: {EffectiveHost}\nЛимит клиентов: {Limit}\nАктивных: {ActiveClients}; истёкших: {ExpiredClients}; сохранённых истёкших: {RetainedClients}\nУстройств без владельца: {OrphanDevices}\n{Traffic}");
    public override string ToString() => "AdminServerSettings [protected]";
}

public sealed class AdminBackupInfo
{
    public required string Id { get; init; }
    public long CreatedAt { get; init; }
    public long Bytes { get; init; }
    public long Clients { get; init; }
    public long Devices { get; init; }
    public bool Valid { get; init; }
    public string Describe() => $"{Id} · {(Valid ? "исправна" : "повреждена")}\nСоздана: {AdminBackupStatus.Date(CreatedAt)}; клиентов: {Clients}; устройств: {Devices}; размер: {DataSize.Format(Bytes)}";
    public override string ToString() => Describe();
}

public sealed class AdminBackupStatus
{
    public bool Enabled { get; init; }
    public int Hours { get; init; }
    public int Retention { get; init; }
    public long Valid { get; init; }
    public long Broken { get; init; }
    public long Bytes { get; init; }
    public long LastSuccess { get; init; }
    public long NextRun { get; init; }
    public bool LastAttemptFailed { get; init; }
    public IReadOnlyList<AdminBackupInfo> Copies { get; init; } = [];
    public string Describe() => $"Резервное копирование: {(Enabled ? "включено" : "выключено")}\nИнтервал: {Hours} ч; хранить копий: {Retention}\nИсправных: {Valid}; повреждённых: {Broken}; размер: {DataSize.Format(Bytes)}\nПоследняя успешная копия: {Date(LastSuccess)}\nСледующая попытка: {Date(NextRun)}" +
        (LastAttemptFailed ? "\nПоследняя попытка завершилась ошибкой. Подробности доступны администратору в журнале сервера." : "");
    public static string Date(long value)
    {
        try { return value == 0 ? "нет" : DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime().ToString("dd.MM.yyyy HH:mm zzz", CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { throw new InvalidDataException(); }
    }
}

public sealed partial class AdminReply
{
    public AdminServerSettings? Settings { get; private init; }
    public AdminBackupStatus? Backups { get; private init; }
    public AdminBackupInfo? Backup { get; private init; }
    public AdminBackupSnapshot? Snapshot { get; private init; }
    public bool RestartRequested { get; private init; }
    private static (AdminServerSettings? Settings, AdminBackupStatus? Backups, AdminBackupInfo? Backup, AdminBackupSnapshot? Snapshot)
        ReadMaintenance(JsonElement root, JsonElement server, AdminOperation op)
    {
        AdminServerSettings? settings = null;
        // Older list fixtures/servers can omit these optional fields. Editing requires all four.
        if (server.ValueKind == JsonValueKind.Object && server.TryGetProperty("dns", out _))
        {
            string dns = Text(server, "dns", 300), ports = Text(server, "default_ports", 32), host = Text(server, "public_ip", 253);
            long limit = Number(server, "max_passwords");
            _ = AdminOperation.Settings(dns, checked((int)limit), ports, host);
            string revision = Text(server, "settings_revision", 64);
            if (revision.Length != 0 && !Regex.IsMatch(revision, @"\A[0-9a-f]{64}\z")) throw new InvalidDataException();
            settings = new() { Revision = revision, Dns = dns, Ports = ports, PublicHost = AdminOperation.NormalizePublicHost(host),
                EffectiveHost = Text(server, "effective_public_ip", 253), Limit = (int)limit,
                ActiveClients = Number(server, "active_password_count"), ExpiredClients = Number(server, "expired_count"),
                RetainedClients = Number(server, "retained_expired_count"), OrphanDevices = Number(server, "orphan_device_count"),
                Traffic = ReadTraffic(server) };
        }
        AdminBackupStatus? status = root.TryGetProperty("backup_status", out var statusJson) ? ReadBackupStatus(statusJson) : null;
        AdminBackupInfo? backup = root.TryGetProperty("backup", out var backupJson) ? ReadBackup(backupJson) : null;
        AdminBackupSnapshot? snapshot = null;
        if (op.Name is "backup-status" or "backup-configure" or "backup-create" or "backup-delete" && status == null ||
            op.Name is "backup-create" or "backup-verify" && backup == null) throw new InvalidDataException();
        if (op.Name == "backup-verify" && (backup!.Id != op.Arguments[2] || !backup.Valid)) throw new InvalidDataException();
        if (op.Name == "backup-export")
            snapshot = AdminBackupSnapshot.Parse(root.GetProperty("backup_document"), op.Arguments[2]);
        return (settings, status, backup, snapshot);
    }
    private static string ReadTraffic(JsonElement server, string title = "Трафик сервера")
    {
        if (!server.TryGetProperty("traffic", out var traffic) || traffic.ValueKind != JsonValueKind.Object) return "Сведения о трафике недоступны.";
        var lines = new List<string> { title + " (принято / отправлено):" };
        foreach (var (key, label) in new[] { ("today", "Сегодня"), ("week", "Неделя"), ("month", "Месяц"), ("all", "Всего") })
        {
            if (!traffic.TryGetProperty(key, out var period) || period.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            lines.Add($"{label}: {DataSize.Format(Number(period, "down"))} / {DataSize.Format(Number(period, "up"))}");
        }
        return string.Join('\n', lines);
    }
    private static AdminBackupInfo ReadBackup(JsonElement json)
    {
        string id = Text(json, "id", 40); AdminOperation.ValidateBackupId(id);
        long created = Number(json, "created_at"); _ = AdminBackupStatus.Date(created);
        return new() { Id = id, CreatedAt = created, Bytes = Number(json, "size_bytes"), Clients = Number(json, "password_count"),
            Devices = Number(json, "device_count"), Valid = RequiredBool(json, "valid") };
    }
    private static bool RequiredBool(JsonElement json, string key) => json.GetProperty(key).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new InvalidDataException() };
    private static AdminBackupStatus ReadBackupStatus(JsonElement json)
    {
        var policy = json.GetProperty("policy"); bool enabled = RequiredBool(policy, "enabled");
        int hours = checked((int)Number(policy, "interval_hours")), retention = checked((int)Number(policy, "retention_count"));
        _ = AdminOperation.ConfigureBackups(enabled, hours, retention);
        json.TryGetProperty("state", out var state);
        var copies = new List<AdminBackupInfo>();
        if (json.TryGetProperty("backups", out var array) && array.ValueKind != JsonValueKind.Null)
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 500) throw new InvalidDataException();
            copies.AddRange(array.EnumerateArray().Select(ReadBackup));
            if (copies.Select(x => x.Id).Distinct().Count() != copies.Count) throw new InvalidDataException();
        }
        return new() { Enabled = enabled, Hours = hours, Retention = retention, Valid = Number(json, "valid_count"), Broken = Number(json, "broken_count"),
            Bytes = Number(json, "total_bytes"), LastSuccess = Number(state, "last_success_at"), NextRun = Number(json, "next_run_at"),
            LastAttemptFailed = Text(state, "last_error", 4096).Length > 0, Copies = copies.AsReadOnly() };
    }
}

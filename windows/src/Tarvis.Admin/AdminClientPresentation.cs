using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public sealed partial class AdminClientInfo
{
    public ClientLimits Limits { get; init; } = new();
    public bool LimitsSupported { get; init; }
    public long LimitsRevision { get; init; }
    public long PurgeAfter { get; init; }
    public IReadOnlyList<string> LimitEvents { get; init; } = [];
    public string Device { get; init; } = "Устройство ещё не привязано.";
    public string Title => Label.Length == 0 ? "Без имени" : Label;
    public string StatusLabel => Status switch { "active" => "Активен", "deactivated" => "Отключён", "expired" or "expired_retained" => "Срок истёк", _ => "Требует проверки" };
    public string ExpiryLabel => ExpiresAt == 0 ? "Без срока" : AdminBackupStatus.Date(ExpiresAt);
    private string connectionState = "";
    private long connectionCheckedAt;
    public string ConnectionState { get => connectionState; init => connectionState = value; }
    public long ConnectionCheckedAt { get => connectionCheckedAt; init => connectionCheckedAt = value; }
    public string DeviceId { get; init; } = "";
    public void ApplyPresence(AdminClientPresence? update)
    {
        if (update == null || update.Password != Password || update.DeviceId != DeviceId)
        { connectionState = ""; connectionCheckedAt = 0; return; }
        connectionState = update.State;
        connectionCheckedAt = update.CheckedAt;
        lastSeen = Math.Max(LastSeen, update.LastSeen);
    }
    public string ConnectionStateAt(long now) =>
        ConnectionState is "online" or "offline" && ConnectionCheckedAt > 0 &&
        ConnectionCheckedAt <= now + 30 && now - ConnectionCheckedAt <= 120 ? ConnectionState : "unknown";
    public string DescribeConnection(long now)
    {
        string state = ConnectionStateAt(now) switch { "online" => "Онлайн", "offline" => "Офлайн", _ => "Статус связи не обновлён" };
        return state + "\nПоследняя связь: " + AdminBackupStatus.Date(LastSeen) +
            (ConnectionCheckedAt > 0 ? "\nПроверено: " + AdminBackupStatus.Date(ConnectionCheckedAt) : "\nСервер не передал состояние подключения.") +
            (ConnectionCheckedAt > 0 ? "\nСостояние обновляется автоматически, пока список открыт." :
                "\nДля статуса онлайн обновите серверную часть.");
    }
    public string LimitsDescription => ClientAdministration.DescribeLimits(Limits);
    public string ConnectionLink(string publicHost, string fallbackHost, string profileName = "")
    {
        var ports = AdminOperation.Ports(Ports);
        return Protocol.ConnectionLink.Build(new() { Host = string.IsNullOrWhiteSpace(publicHost) ? fallbackHost : publicHost,
            Password = Password, Hashes = Hashes, DtlsPort = ports[0], WgPort = ports[1], LocalPort = ports[2],
            Name = string.IsNullOrWhiteSpace(profileName) ? Title : profileName });
    }
}

public static class ClientAdministration
{
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
    public static string GeneratePassword() => string.Concat(Enumerable.Range(0, 16).Select(_ => PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)]));
    public static void ValidatePassword(string value, string mainPassword, IEnumerable<string> existing)
    {
        if (value.Length != 16 || value.Any(c => !PasswordAlphabet.Contains(c)))
            throw new ProfileEditException("Нужен пароль из 16 символов: латинские буквы и цифры. Символы I, O, i, l, o, 0 и 1 не поддерживаются.");
        if (value == mainPassword) throw new ProfileEditException("Пароль клиента не должен совпадать с главным паролем сервера.");
        if (existing.Contains(value, StringComparer.Ordinal)) throw new ProfileEditException("Клиент с таким паролем уже существует.");
    }
    public static ClientLimits ParseLimits(string quotaGb, string downloadMbps, string uploadMbps, bool split = false, string quotaDownGb = "0", string quotaUpGb = "0", ClientLimits? previous = null) => new()
    {
        QuotaMode = split ? "split" : "total",
        DownloadQuotaBytes = split ? ParseAmount(quotaDownGb, 1_000_000_000, ClientLimits.MaxQuota, "квоту приёма") : previous?.DownloadQuotaBytes ?? 0,
        UploadQuotaBytes = split ? ParseAmount(quotaUpGb, 1_000_000_000, ClientLimits.MaxQuota, "квоту отдачи") : previous?.UploadQuotaBytes ?? 0,
        QuotaBytes = split ? previous?.QuotaBytes ?? 0 : ParseAmount(quotaGb, 1_000_000_000, ClientLimits.MaxQuota, "квоту трафика"),
        DownloadKbps = ParseAmount(downloadMbps, 1000, ClientLimits.MaxRate, "скорость скачивания"),
        UploadKbps = ParseAmount(uploadMbps, 1000, ClientLimits.MaxRate, "скорость отправки")
    };
    private static long ParseAmount(string text, long multiplier, long maximum, string label)
    {
        string value = text.Trim().Replace(',', '.');
        if (value.Length <= 24 && Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+)?\z") &&
            decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number) &&
            number >= 0 && number <= (decimal)maximum / multiplier)
        {
            decimal raw = number * multiplier;
            if (raw == decimal.Truncate(raw)) return (long)raw;
        }
        throw new ProfileEditException($"Проверьте {label}: укажите число от 0 до {Amount(maximum, multiplier)}. Ноль означает отсутствие ограничения.");
    }
    public static string Amount(long value, long divisor) => ((decimal)value / divisor).ToString("0.#########", CultureInfo.CurrentCulture);
    public static string QuotaAmount(long value) => Amount(value, 1_000_000_000) + " ГБ";
    public static string DescribeLimits(ClientLimits value)
    {
        string Speed(long rate) => rate == 0 ? "без ограничения" : Amount(rate, 1000) + " Мбит/с";
        string Volume(long n) => n==0 ? "без ограничения" : Amount(n,1_000_000_000)+" ГБ";
        if (value.Split) return $"Квота приёма: {Volume(value.DownloadQuotaBytes)}; отдачи: {Volume(value.UploadQuotaBytes)}\n" +
            $"Учтено: приём {QuotaAmount(value.DownloadUsedBytes)}; отдача {QuotaAmount(value.UploadUsedBytes)}\n" +
            (value.Unattributed>0 ? $"Старый расход без направления: {QuotaAmount(value.Unattributed)}; учтён в обеих квотах.\n" : "") +
            $"Скорость: приём {Speed(value.DownloadKbps)}; отдача {Speed(value.UploadKbps)}" +
            (value.Exhausted ? "\nКвота исчерпана." : "") + (value.QuotaHeld ? "\nПередача приостановлена на время переноса." : "");
        return $"Квота: {(value.QuotaBytes == 0 ? "без ограничения" : Amount(value.QuotaBytes, 1_000_000_000) + " ГБ")}\n" +
            $"Израсходовано по квоте: {QuotaAmount(value.UsedBytes)}\n" +
            $"Скачивание: {Speed(value.DownloadKbps)}; отправка: {Speed(value.UploadKbps)}" +
            (value.Exhausted ? "\nКвота исчерпана." : "") + (value.QuotaHeld ? "\nПередача приостановлена на время переноса." : "");
    }
}

public sealed partial class AdminReply
{
    private static string ReadDevice(JsonElement client)
    {
        if (!client.TryGetProperty("device", out var device) || device.ValueKind == JsonValueKind.Null) return "Устройство ещё не привязано.";
        if (device.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        string Value(string key, int limit = 512) { string value = Text(device, key, limit); return value.Length == 0 ? "не указано" : value; }
        return $"Название: {Value("name")}\nИдентификатор: {Value("device_id")}\nАдрес VPN: {Value("ip", 64)}\n" +
            $"Производитель: {Value("manufacturer")}; модель: {Value("model")}\n" +
            $"ОС: {Value("android_version")}; SDK: {Number(device, "sdk")}\nПриложение: {Value("app_version")}\n" +
            $"Архитектура: {Value("abi")}\nРегион: {Value("country")}; язык: {Value("locale")}\n" +
            $"Часовой пояс: {Value("time_zone")}\nВнешний IP: {Value("remote_ip", 64)}\nПоследняя связь: {AdminBackupStatus.Date(Math.Max(Number(device, "last_seen_at"), Number(client, "connection_last_seen")))}";
    }
    private static IReadOnlyList<string> ReadLimitEvents(JsonElement client)
    {
        if (!client.TryGetProperty("limits", out var limits) || !limits.TryGetProperty("events", out var events) || events.ValueKind == JsonValueKind.Null) return [];
        if (events.ValueKind != JsonValueKind.Array || events.GetArrayLength() > 50) throw new InvalidDataException();
        return events.EnumerateArray().Select(item => AdminBackupStatus.Date(Number(item, "at")) + " · " + (Text(item, "code", 64) switch
        {
            "limits_updated" => "Ограничения изменены", "quota_reset" => "Начат новый отсчёт квоты",
            "download_quota_exhausted" => "Квота приёма исчерпана", "upload_quota_exhausted" => "Квота отдачи исчерпана",
            "download_quota_near_limit" => "Израсходовано 90% квоты приёма", "upload_quota_near_limit" => "Израсходовано 90% квоты отдачи",
            "quota_exhausted" => "Квота исчерпана; передача остановлена", "quota_available" => "Квота снова доступна",
            "quota_near_limit" => "Израсходовано 90% квоты", "quota_held" => "Передача приостановлена на время переноса",
            "quota_resumed" => "Передача после переноса разрешена", "quota_recovered" => "Расход восстановлен после остановки сервера",
            "quota_storage_failed" => "Не удалось сохранить расход; передача приостановлена",
            "quota_storage_recovered" => "Сохранение расхода восстановлено; передача разрешена", _ => "Событие управления ограничениями"
        })).ToArray();
    }
    public string DescribeDevice(AdminClientInfo client, ServerAccess access) => AdminPresentation.CleanLines(new Redactor(Secrets(access)), client.Device);
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

public sealed class VkAccountException(string code, bool localGate = false) : Exception("VkAccount [" + code + "]")
{ public string Code { get; } = code; public bool LocalGate { get; } = localGate; }

public static class VkAccountPolicy
{
    public const string Home = "https://calls.vk.ru/";
    public const string Login = "https://calls.vk.ru/call.php?act=standalone_login";
    public const string Api = "https://api.vk.ru/method/";
    public const string ApiVersion = "5.231", CreateApiVersion = "5.199", CallProtocolVersion = "5";
    public const long CreationWindowMilliseconds = 3600000;
    public const int CreationWindowLimit = 8;
    public const int SpacingMilliseconds = 1500, CheckCooldownSeconds = 30, MaximumCalls = 4;
    public const string RiskNotice = "Режим разработан с упором на безопасность аккаунта. Но ВК может изменить правила, заморозить или заблокировать аккаунт. Используйте с осторожностью.";
    public static readonly string[] AccessCodes = ["LOGIN_REQUIRED", "API_REFRESH_REQUIRED", "SESSION_EXPIRED", "WEB_LOGIN_REQUIRED"];
    public static readonly string[] AccountBlocks = ["CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "ACCOUNT_RESTRICTED", "ACCOUNT_CHANGED", "VK_7", "VK_15", "VK_1051", "LOGOUT_PENDING"];
    // Internal execution failures do not establish that a mutating request had
    // no effect. In particular calls.start has no documented idempotency key.
    public static bool DefinitiveCreationRejection(string code) =>
        Regex.IsMatch(code, "\\AVK_[0-9]+\\z") && code is not ("VK_1" or "VK_10" or "VK_13" or "VK_36") ||
        code is "CAPTCHA_REQUIRED" or "LIMITED" or "API_REFRESH_REQUIRED" or "SESSION_EXPIRED" or "ACCOUNT_RESTRICTED" or "CALL_UNAVAILABLE";
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Scope(ProfileStore store, int slot)
    {
        store.Validate();
        if (slot is < 0 or > 2 || store.Profiles[slot].VkAccountId.Length == 0) throw new InvalidDataException("Account owner missing");
        return Hash("vk-calls-v1|" + store.DeviceId + "|" + slot + "|" + store.Profiles[slot].VkAccountId);
    }
    public static bool TrustedPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && url.Length <= 16384 &&
        u.Scheme == "https" && u.Port == 443 && u.UserInfo.Length == 0 &&
        (u.Host is "vk.ru" or "vk.com" || u.Host.EndsWith(".vk.ru", StringComparison.Ordinal) || u.Host.EndsWith(".vk.com", StringComparison.Ordinal));
    public static bool SessionPage(string url) => TrustedPage(url) && new Uri(url) is { Host: "calls.vk.ru", Query: "", Fragment: "" } u && u.AbsolutePath is "/" or "/index.php";
    public static string Endpoint(string value)
    {
        if (value.Length == 0) return "https://calls.okcdn.ru/fb.do";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Port != 443 || u.UserInfo.Length > 0 ||
            u.Query.Length > 0 || u.Fragment.Length > 0 || u.AbsolutePath is not ("/" or "/fb.do") ||
            !(u.Host is "calls.okcdn.ru" or "api.mycdn.me" or "api.ok.ru" || u.Host.EndsWith(".calls.okcdn.ru", StringComparison.Ordinal)))
            throw new VkAccountException("VK_RESPONSE");
        return "https://" + u.Host + "/fb.do";
    }
    public static string? TurnAddress(string value)
    {
        if (value.Length > 512 || !(value.StartsWith("turn:", StringComparison.Ordinal) || value.StartsWith("turns:", StringComparison.Ordinal))) return null;
        string scheme = value[..value.IndexOf(':')];
        if (!Uri.TryCreate("wdtt-turn://" + value[(scheme.Length + 1)..].TrimStart('/'), UriKind.Absolute, out var u) ||
            u.UserInfo.Length > 0 || u.Fragment.Length > 0 || u.Host.Length is < 1 or > 253 || u.AbsolutePath is not ("" or "/") ||
            u.Query is not ("" or "?transport=udp" or "?transport=tcp")) return null;
        int port = u.Port == -1 ? scheme == "turns" ? 5349 : 3478 : u.Port;
        if (port is < 1 or > 65535) return null;
        return scheme + ":" + u.Host + ":" + port + u.Query;
    }
    public static string CreatedHash(JsonElement result)
    {
        if (result.TryGetProperty("error", out _) || result.TryGetProperty("error_code", out _) ||
            !result.TryGetProperty("response", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("call_id", out var id) || id.ValueKind != JsonValueKind.String ||
            !Regex.IsMatch(id.GetString() ?? "", "\\A[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\\z"))
            throw new VkAccountException("CREATE_UNKNOWN");
        foreach (string key in new[] { "join_link", "vk_join_link" })
            if (body.TryGetProperty(key, out var link) && link.ValueKind == JsonValueKind.String &&
                Tarvis.Protocol.VkHashes.Normalize(link.GetString() ?? "") is { Length: > 0 and <= 512 } hash &&
                hash.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return hash;
        throw new VkAccountException("CREATE_UNKNOWN");
    }
    public static string ProviderError(JsonElement error, bool sdk = false)
    {
        int n = error.TryGetProperty("error_code", out var number) && number.TryGetInt32(out int parsed) ? parsed : -1;
        string text = error.TryGetProperty("error_msg", out var message) ? (message.GetString() ?? "").ToLowerInvariant() : "";
        if (n == 14) return "CAPTCHA_REQUIRED";
        if (n is 17 or 18 or 37 || text.Contains("frozen") || text.Contains("account is blocked") || text.Contains("user is blocked")) return "ACCOUNT_RESTRICTED";
        if (n is 6 or 9 or 29 || !sdk && n == 103 || text.Contains("flood") || text.Contains("rate limit")) return "LIMITED";
        if (n == 5 || sdk && n is 102 or 103 or 104) return sdk ? "SESSION_EXPIRED" : "API_REFRESH_REQUIRED";
        if (n is 951 or 954 or 9000 or 9008) return "CALL_UNAVAILABLE";
        return n is >= 0 and <= 1000000 ? (sdk ? "SDK_" : "VK_") + n : "VK_RESPONSE";
    }
    public static string Message(string code) => code switch
    {
        "LOGIN_REQUIRED" or "WEB_LOGIN_REQUIRED" => "Подтвердите вход в ВК. Сохранённые ВК-хеши не удалены.",
        "API_REFRESH_REQUIRED" or "SESSION_EXPIRED" => "Для этого действия нужен свежий доступ ВК. Рабочие сессии звонков и ВК-хеши сохранены.",
        "SESSION_RENEW_REQUIRED" => "ВК отклонил сессию звонков или её ответ был потерян. Разрешите восстановление в настройках аккаунта. Новые звонки не создаются.",
        "ACCOUNT_CHANGED" => "Открыт другой аккаунт ВК. Подтвердите его использование отдельно.",
        "ACCOUNT_RESTRICTED" => "ВК ограничил аккаунт. Проверьте его на официальной странице ВК. Запросы приостановлены.",
        "CAPTCHA_REQUIRED" => "ВК запросил проверку. Пройдите её, затем повторите нужное действие.",
        "CAPTCHA_UNAVAILABLE" => "ВК не предоставил совместимую страницу проверки. Проверьте аккаунт на официальном сайте.",
        "LIMITED" => "ВК ограничил частоту запросов. Подождите перед следующей попыткой.",
        "PAUSED" => "Перед повторным запросом нужна небольшая пауза. Вход и ВК-хеши сохранены.",
        "CHECK_COOLDOWN" => "Этот ВК-хеш недавно проверялся. Повторная проверка доступна через 30 секунд.",
        "CREATE_BLOCKED" or "CREATE_UNKNOWN" => "Ответ на прошлое создание не получен. Уже полученные ВК-хеши сохранены. Можно явно продолжить получение; скрытых повторов нет.",
        "CREATE_BUDGET" => "За последний час уже отправлено 8 запросов создания. Используйте сохранённые ВК-хеши или дождитесь освобождения лимита.",
        "VK_10" => "ВК сообщил внутреннюю ошибку (код 10). Это не означает потерю входа. Полученные ВК-хеши сохранены.",
        "SDK_1107" => "Сервис звонков ВК отклонил запрос (код 1107). Это не подтверждает потерю входа или неисправность хешей. Вход и хеши сохранены.",
        "SDK_10" => "Сервис звонков не разрешил запрос (код 10). Сохранённый вход и ВК-хеши не удалены.",
        "CALL_UNAVAILABLE" => "Звонок закрыт или ВК-хеш недоступен. Выберите другой сохранённый ВК-хеш.",
        "CALL_FULL" => "В звонке ВК нет свободных мест. Используйте другой сохранённый ВК-хеш или попробуйте позже.",
        "STORAGE_LOCKED" => "Защищённое хранилище ВК недоступно. Запросы к аккаунту не выполняются.",
        "NETWORK_BLOCKED" => "Windows не разрешила прямое соединение с ВК. Причиной может быть другой VPN: проверьте его исключения или отключите на время входа.",
        "NETWORK_REQUIRED" => "Прямая сеть компьютера недоступна для ВК. Проверьте подключение и настройки другого VPN.",
        "NETWORK_DNS" => "Не удалось определить адрес ВК в прямой сети. Проверьте соединение и DNS.",
        "NETWORK_CHANGED" => "Сеть изменилась во время запроса. Повторите нужное действие; вход и ВК-хеши сохранены.",
        "NETWORK" or "TIMEOUT" => "Не удалось дождаться ответа ВК. Проверьте сеть и повторите нужное действие.",
        "TLS" => "Не удалось проверить защищённое соединение с ВК. Страница входа остановлена.",
        "WEB_RENDER" => "Страница входа завершилась с ошибкой. Откройте её снова. Сохранённые данные не удалены.",
        "WEB_RUNTIME" => "Для входа нужен Microsoft Edge WebView2. Установите его через восстановление приложения в установщике, затем повторите вход.",
        "WEB_PROTOCOL" => "Страница ВК не подготовила доступ. Повторите открытие входа.",
        "WEB_SESSION_TIMEOUT" => "Не удалось завершить вход: страница ВК не ответила вовремя. Повторите вход; сохранённые данные не удалены.",
        "LOGOUT_PENDING" => "Локальный выход ещё не завершён. Завершите его перед новым входом.",
        "PROFILE_CHANGED" => "Профиль изменён. Результат прежней операции не применён.",
        "FOREGROUND_REQUIRED" => "Откройте настройки аккаунта ВК и повторите действие.",
        "BUSY" => "Другая операция ВК ещё выполняется. Дождитесь её завершения.",
        _ => "ВК не выполнил запрос (" + code + "). Сохранённые данные не удалены."
    };
}

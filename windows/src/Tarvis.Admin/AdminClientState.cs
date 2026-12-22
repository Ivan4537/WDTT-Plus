using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed class AdminHistory
{
    public string DeviceId { get; private init; } = "";
    public string Name { get; private init; } = "";
    public string Address { get; private init; } = "";
    public string Country { get; private init; } = "";
    public string Status { get; private init; } = "";
    public string Note { get; private init; } = "";
    public long BoundAt { get; private init; }
    public long UnboundAt { get; private init; }
    public long EventAt { get; private init; }
    public override string ToString() => "AdminHistory [protected]";
    internal static IReadOnlyList<AdminHistory> Read(JsonElement root)
    {
        if (!root.TryGetProperty("bind_history", out var items) || items.ValueKind == JsonValueKind.Null) return [];
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 50) throw new InvalidDataException();
        return items.EnumerateArray().Select(x => new AdminHistory {
            DeviceId = StateJson.Text(x, "device_id", 256), Name = StateJson.Text(x, "device_name", 512),
            Address = StateJson.Text(x, "device_ip", 64), Country = StateJson.Text(x, "country", 128),
            Status = StateJson.Text(x, "status", 64), Note = StateJson.Text(x, "note", 1024),
            BoundAt = StateJson.Number(x, "bound_at"), UnboundAt = StateJson.Number(x, "unbound_at"), EventAt = StateJson.Number(x, "event_at")
        }).ToArray();
    }
    internal string Describe(Redactor clean) => AdminPresentation.CleanLines(clean,
        $"{(Name.Length == 0 ? "Без названия" : Name)} · {StatusLabel}\nПривязка: {AdminBackupStatus.Date(BoundAt)}; отвязка: {AdminBackupStatus.Date(UnboundAt)}\nСобытие: {AdminBackupStatus.Date(EventAt)}; адрес VPN: {Address}; страна: {Country}\n{Note}");
    private string StatusLabel => Status switch { "active" => "привязано", "unbound" => "отвязано", "denied_mismatch" => "попытка входа с другого устройства", _ => "другое событие" };
}

public sealed partial class AdminClientInfo
{
    public IReadOnlyList<AdminHistory> History { get; init; } = [];
    public string DeviceName { get; init; } = "";
    private long lastSeen;
    public long LastSeen { get => lastSeen; init => lastSeen = value; }
    public string Traffic { get; init; } = "";
}

public sealed partial class AdminReply
{
    public AdminClientState? ClientState { get; private init; }
    public string DescribeHistory(AdminClientInfo client, ServerAccess access)
    {
        var clean = new Redactor(Secrets(access));
        return Describe(client, clean) + "\n" + AdminPresentation.CleanLines(clean, $"Устройство: {client.DeviceName}; последний ответ: {AdminBackupStatus.Date(client.LastSeen)}\n{client.Traffic}") +
            $"\nСобытий привязки: {client.History.Count}\n" + string.Join("\n\n", client.History.Reverse().Select(x => x.Describe(clean)));
    }
}

internal static class AdminPresentation
{
    internal static string CleanLines(Redactor clean, string text) => string.Join('\n', text.Split('\n').Select(clean.Clean));
}

// The existing server's client_state v1 document, without a second transfer envelope.
// The server restores history and counters, never a live device/key binding.
public sealed class AdminClientState
{
    public const int MaxBytes = 128 * 1024;
    public string Password { get; }
    public string Json { get; }
    public long DownBytes { get; }
    public long UpBytes { get; }
    public int HistoryCount { get; }
    public string OperationId { get; }
    private AdminClientState(JsonElement root)
    {
        Password = StateJson.Text(root, "password", 1024);
        if (Password.Length == 0 || Password.Any(char.IsControl) || StateJson.Number(root, "version") is not (1 or 2)) throw new InvalidDataException();
        DownBytes = StateJson.Number(root, "down_bytes"); UpBytes = StateJson.Number(root, "up_bytes");
        HistoryCount = AdminHistory.Read(root).Count;
        if (root.TryGetProperty("traffic", out var traffic) && traffic.ValueKind != JsonValueKind.Null)
        {
            if (traffic.ValueKind != JsonValueKind.Array || traffic.GetArrayLength() > 400) throw new InvalidDataException();
            foreach (var bucket in traffic.EnumerateArray())
            {
                if (!DateOnly.TryParseExact(StateJson.Text(bucket, "date", 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new InvalidDataException();
                _ = StateJson.Number(bucket, "down_bytes"); _ = StateJson.Number(bucket, "up_bytes");
            }
        }
        if (root.TryGetProperty("traffic_imports", out var imports) && imports.ValueKind != JsonValueKind.Null)
        {
            if (imports.ValueKind != JsonValueKind.Object || imports.EnumerateObject().Count() > 1024) throw new InvalidDataException();
            foreach (var entry in imports.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || Encoding.UTF8.GetByteCount(entry.Name) > 160 || entry.Name.Any(char.IsControl)) throw new InvalidDataException();
                _ = StateJson.Number(entry.Value, "down_bytes"); _ = StateJson.Number(entry.Value, "up_bytes"); _ = StateJson.Number(entry.Value, "applied_at");
            }
        }
        Json = JsonSerializer.Serialize(root);
        byte[] bytes = Encoding.UTF8.GetBytes(Json);
        try { OperationId = "windows-state-" + Convert.ToHexStringLower(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public static AdminClientState Parse(string json, string? expectedPassword = null)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new InvalidDataException();
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
        StateJson.Unique(document.RootElement);
        var value = new AdminClientState(document.RootElement);
        if (expectedPassword != null && value.Password != expectedPassword) throw new InvalidDataException();
        return value;
    }
    public override string ToString() => "AdminClientState [protected]";
}

internal static class StateJson
{
    internal static string Text(JsonElement root, string key, int max)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (!root.TryGetProperty(key, out var value)) return "";
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > max) throw new InvalidDataException();
        return value.GetString()!;
    }
    internal static long Number(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (!root.TryGetProperty(key, out var value)) return 0;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number) || number < 0) throw new InvalidDataException();
        return number;
    }
    internal static void Unique(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in root.EnumerateObject()) { if (!keys.Add(item.Name)) throw new InvalidDataException(); Unique(item.Value); }
        }
        else if (root.ValueKind == JsonValueKind.Array) foreach (var item in root.EnumerateArray()) Unique(item);
    }
}

public sealed partial class AdminOperation
{
    public static AdminOperation ImportClientState(AdminClientState state)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(state.Json);
        try { return new(true, "import-client-state", "--password", state.Password, "--operation-id", state.OperationId,
            "--state", Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public void ValidateRequestSize(string mainPassword)
    {
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { main_password = mainPassword, args = Arguments });
        try
        {
            if (request.Length >= 64 * 1024) throw new ProfileEditException("Запрос превышает предел сервера (64 КиБ). История не отправлена; используйте резервную копию для переноса такого объёма.");
        }
        finally { CryptographicOperations.ZeroMemory(request); }
    }
}

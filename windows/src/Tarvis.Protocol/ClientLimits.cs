using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tarvis.Protocol;

// Administrative transfer data only. These values never enter connection links.
public sealed record ClientLimits
{
    public const long MaxQuota = 1_000_000_000_000_000;
    public const long MaxCounter = (1L << 61) - 1;
    public const long MaxRate = 10_000_000;
    [JsonPropertyName("quota_mode")] public string QuotaMode { get; init; } = "total";
    [JsonPropertyName("download_quota_bytes")] public long DownloadQuotaBytes { get; init; }
    [JsonPropertyName("upload_quota_bytes")] public long UploadQuotaBytes { get; init; }
    [JsonPropertyName("download_used_bytes")] public long DownloadUsedBytes { get; init; }
    [JsonPropertyName("upload_used_bytes")] public long UploadUsedBytes { get; init; }
    [JsonPropertyName("version")] public long Version { get; init; }
    [JsonIgnore] public bool Split => QuotaMode == "split";
    [JsonIgnore] public long Unattributed => UsedBytes - DownloadUsedBytes - UploadUsedBytes;
    [JsonIgnore] public bool DirectionalState => Split || DownloadQuotaBytes > 0 || UploadQuotaBytes > 0 || DownloadUsedBytes > 0 || UploadUsedBytes > 0;
    [JsonPropertyName("quota_bytes")] public long QuotaBytes { get; init; }
    [JsonPropertyName("download_kbps")] public long DownloadKbps { get; init; }
    [JsonPropertyName("upload_kbps")] public long UploadKbps { get; init; }
    [JsonPropertyName("used_bytes")] public long UsedBytes { get; init; }
    [JsonPropertyName("quota_held")] public bool QuotaHeld { get; init; }
    [JsonIgnore] public bool HasState => DirectionalState || QuotaBytes > 0 || DownloadKbps > 0 || UploadKbps > 0 || UsedBytes > 0 || QuotaHeld;
    [JsonIgnore] public bool Exhausted => Split ? (DownloadQuotaBytes > 0 && DownloadUsedBytes + Unattributed >= DownloadQuotaBytes) || (UploadQuotaBytes > 0 && UploadUsedBytes + Unattributed >= UploadQuotaBytes) : QuotaBytes > 0 && UsedBytes >= QuotaBytes;

    public void Validate()
    {
        if (QuotaBytes is < 0 or > MaxQuota || UsedBytes is < 0 or > MaxCounter || QuotaMode is not ("total" or "split") ||
            DownloadQuotaBytes is < 0 or > MaxQuota || UploadQuotaBytes is < 0 or > MaxQuota ||
            DownloadUsedBytes < 0 || UploadUsedBytes < 0 || DownloadUsedBytes > UsedBytes || UploadUsedBytes > UsedBytes - DownloadUsedBytes ||
            DownloadKbps is < 0 or > MaxRate || UploadKbps is < 0 or > MaxRate)
            throw new FormatException("Недопустимая квота или скорость клиента.");
    }
    public static ClientLimits Read(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new FormatException("Ограничения клиента повреждены.");
        long ReadNumber(string key)
        {
            if (!json.TryGetProperty(key, out var value)) return 0;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number)) throw new FormatException("Ограничения клиента повреждены.");
            return number;
        }
        bool held = false;
        if (json.TryGetProperty("quota_held", out var state))
        {
            if (state.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new FormatException("Ограничения клиента повреждены.");
            held = state.GetBoolean();
        }
        string mode = "total";
        if (json.TryGetProperty("quota_mode", out var modeValue)) {
            if (modeValue.ValueKind != JsonValueKind.String) throw new FormatException("Режим квоты повреждён.");
            mode = modeValue.GetString()!; if (mode.Length == 0) mode = "total";
        }
        var result = new ClientLimits { QuotaMode=mode, Version=ReadNumber("version"),
            DownloadQuotaBytes=ReadNumber("download_quota_bytes"),UploadQuotaBytes=ReadNumber("upload_quota_bytes"),
            DownloadUsedBytes=ReadNumber("download_used_bytes"),UploadUsedBytes=ReadNumber("upload_used_bytes"), QuotaBytes = ReadNumber("quota_bytes"), DownloadKbps = ReadNumber("download_kbps"),
            UploadKbps = ReadNumber("upload_kbps"), UsedBytes = ReadNumber("used_bytes"), QuotaHeld = held };
        result.Validate(); return result;
    }
}

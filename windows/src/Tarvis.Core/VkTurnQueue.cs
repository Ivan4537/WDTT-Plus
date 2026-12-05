using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

// Account tokens stay in the interactive user's DPAPI-protected runtime. The
// service brokers only derived, bounded TURN results for its current child.
public sealed class VkTurnQueue
{
    private readonly Dictionary<string, VkTurnPrompt> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> seen = new(StringComparer.Ordinal);
    private static bool Hex(string value, int length) => value.Length == length && value.All(c => char.IsAsciiHexDigitLower(c));
    public static string Digest(string hash) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hash)));
    public int Count(long now) { Expire(now); return pending.Count; }
    public VkTurnPrompt? First(long now) { Expire(now); return pending.Values.FirstOrDefault(); }
    public void Clear() { pending.Clear(); seen.Clear(); }
    private void Expire(long now)
    {
        foreach (string key in pending.Where(x => x.Value.ExpiresAt <= now).Select(x => x.Key).ToArray()) pending.Remove(key);
        foreach (string key in seen.Where(x => x.Value <= now).Select(x => x.Key).ToArray()) seen.Remove(key);
    }
    public bool Add(string line, Guid instance, long generation, StartRequest start, bool checking, long now)
    {
        if (!line.StartsWith("VK_AUTH_REQUEST|", StringComparison.Ordinal)) return false;
        string[] fields = line.Split('|');
        Expire(now);
        if (!start.VkAuthorized || fields.Length != 5 || !Hex(fields[1], 32) || !Hex(fields[2], 64) ||
            !int.TryParse(fields[3], out int group) || group is < 0 or > 4096 || fields[4] is not ("turn" or "check") ||
            !Hex(start.VkAccountScope, 64) || pending.Count >= 64 || seen.ContainsKey(fields[1])) return false;
        string[] hashes = (VkHashes.Normalize(start.Connection.Hashes) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        string? configured = hashes.FirstOrDefault(hash => Digest(hash) == fields[2]);
        if (configured == null) return false;
        pending.Add(fields[1], new(instance, generation, start.Slot, start.VkAccountScope, fields[1], fields[2], group,
            checking ? "check" : fields[4], now + 85, configured));
        seen[fields[1]] = now + 90;
        return true;
    }
    public string? Take(VkTurnAnswer answer, Guid instance, long generation, long now)
    {
        Expire(now);
        if (answer.InstanceId != instance || answer.Generation != generation || !Hex(answer.RequestId, 32) ||
            !pending.TryGetValue(answer.RequestId, out var item) || item.InstanceId != instance || item.Generation != generation ||
            !ValidPayload(answer.Payload, now)) return null;
        pending.Remove(answer.RequestId);
        return "VK_AUTH_RESULT|" + answer.RequestId + "|" + answer.Payload;
    }
    public static string Encode(object value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, PipeProtocol.Json);
        try
        {
            if (bytes.Length > 32768) throw new InvalidDataException();
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public static string ErrorCode(string payload)
    {
        byte[]? bytes = null;
        try
        {
            if (payload.Length is < 1 or > 44000) return "";
            string value = payload.Replace('-', '+').Replace('_', '/');
            bytes = Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
            using var json = JsonDocument.Parse(bytes);
            string code = json.RootElement.TryGetProperty("code", out var error) ? error.GetString() ?? "" : "";
            return Regex.IsMatch(code, "\\A[A-Z0-9_]{1,64}\\z") ? code : "";
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { return ""; }
        finally { if (bytes != null) CryptographicOperations.ZeroMemory(bytes); }
    }
    private static bool ValidPayload(string payload, long now)
    {
        if (payload.Length is < 1 or > 44000 || payload.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) return false;
        byte[]? raw = null;
        try
        {
            string value = payload.Replace('-', '+').Replace('_', '/');
            raw = Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
            if (raw.Length > 32768) return false;
            using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 4 });
            var body = json.RootElement;
            if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Any(x =>
                x.Name is not ("ok" or "username" or "password" or "addresses" or "until" or "code" or "cached"))) return false;
            if (body.TryGetProperty("code", out var error))
                return error.ValueKind == JsonValueKind.String && Regex.IsMatch(error.GetString()!, "\\A[A-Z0-9_]{1,64}\\z");
            if (!body.GetProperty("ok").GetBoolean()) return false;
            string user = body.GetProperty("username").GetString()!, password = body.GetProperty("password").GetString()!;
            long until = body.GetProperty("until").GetInt64();
            if (user.Length is < 1 or > 4096 || password.Length is < 1 or > 8192 || (user + password).Any(char.IsControl) ||
                until <= now * 1000 || until > (now + 86400) * 1000) return false;
            var addresses = body.GetProperty("addresses").EnumerateArray().ToArray();
            return addresses.Length is > 0 and <= 32 && addresses.All(x => VkAccountPolicy.TurnAddress(x.GetString() ?? "") != null);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException) { return false; }
        finally { if (raw != null) CryptographicOperations.ZeroMemory(raw); }
    }
}

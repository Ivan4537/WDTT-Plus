using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class CaptchaInteraction
{
    public static bool TrustedUri(string value) => value.Length <= 2048 && !value.Any(char.IsControl) && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host is "vk.com" or "vk.ru" or "api.vk.com" or "api.vk.ru" or "id.vk.com" or "id.vk.ru";
    public static CaptchaPrompt? Parse(string line, Guid instance, long generation, long now)
    {
        if (!line.StartsWith("CAPTCHA_SOLVE|", StringComparison.Ordinal) || line.Length > 4096 || line.Any(char.IsControl)) return null;
        string[] fields = line.Split('|');
        if (fields.Length != 5 || !ValidId(fields[1]) || fields[2] is not ("auto" or "manual" or "selected") || !TrustedUri(fields[3]) ||
            fields[4].Length is < 1 or > 1024 || fields[4].Any(char.IsControl)) return null;
        return new() { InstanceId = instance, Generation = generation, RequestId = fields[1], Url = fields[3], Mode = fields[2], ExpiresAt = now + (fields[2] == "auto" ? 25 : 180) };
    }
    public static bool ValidId(string value) => Regex.IsMatch(value, @"\A[0-9]{1,9}-[0-9]{1,20}\z");
    public static bool ValidResult(string value) => value.Length is > 0 and <= 4096 && !value.Any(char.IsControl) && !value.Contains('|');
    public static bool ContinuesAutomaticChain(string value) => value is "error:auto_no_result" or "error:auto_check_not_sent";
    public static string? ReadSuccess(string requestUri, ReadOnlyMemory<byte> json)
    {
        if (!TrustedUri(requestUri) || new Uri(requestUri).AbsolutePath != "/method/captchaNotRobot.check" || json.Length > 64 * 1024) return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            if (document.RootElement.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object &&
                response.TryGetProperty("success_token", out var token) && token.ValueKind == JsonValueKind.String && token.GetString() is { } result && ValidResult(result) && !result.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) return result;
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed class CaptchaQueue
{
    private readonly List<CaptchaPrompt> pending = [];
    public int Count(long now) => pending.Count(p => p.ExpiresAt > now);
    public CaptchaPrompt? First(long now) { pending.RemoveAll(p => p.ExpiresAt <= now); return pending.FirstOrDefault(); }
    public bool Add(CaptchaPrompt prompt, long now)
    {
        pending.RemoveAll(p => p.ExpiresAt <= now);
        if (pending.Count >= 4 || pending.Any(p => p.RequestId == prompt.RequestId)) return false;
        pending.Add(prompt); return true;
    }
    public bool Take(CaptchaAnswer answer, long now)
    {
        var prompt = pending.FirstOrDefault(p => p.InstanceId == answer.InstanceId && p.Generation == answer.Generation && p.RequestId == answer.RequestId && p.ExpiresAt > now);
        if (prompt == null || !CaptchaInteraction.ValidResult(answer.Result)) return false;
        pending.Remove(prompt); return true;
    }
    public void Clear() => pending.Clear();
}

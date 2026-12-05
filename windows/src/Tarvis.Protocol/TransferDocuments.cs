using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tarvis.Protocol;

public enum TransferKind { Connection, Client, AdminSettings, ServerBackup, PlainAdminSettings, PlainServerBackup }

public sealed class ClientTransfer
{
    public string Password { get; init; } = "";
    public string Label { get; init; } = "";
    public string Hashes { get; init; } = "";
    public long ExpiresAt { get; init; }
    public bool Deactivated { get; init; }
    public long CreatedAt { get; init; }
    public ClientLimits Limits { get; init; } = new();
    public override string ToString() => "ClientTransfer [protected]";
}

// This is the existing Android transfer envelope, not a Windows-specific format.
public static class TransferDocuments
{
    public const int MaxDocumentChars = 24_000_000;
    public const int MaxPlaintextBytes = 16_000_000;
    public const int MaxClientChars = 64 * 1024;
    private const int Iterations = 210_000;
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static TransferKind Identify(string input)
    {
        string value = Clean(input);
        if (!value.StartsWith('{'))
        {
            ConnectionLink.Parse(value, allowMissingHashes: true);
            return TransferKind.Connection;
        }
        using var document = ParseJson(value);
        var json = document.RootElement;
        string format = Text(json, "format");
        if (format == "wdtt-server-backup") return TransferKind.PlainServerBackup;
        if (format == "wdtt-plus-client" && Number(json, "version", -1) is 1 or 2 or 3) return TransferKind.Client;
        if (Number(json, "version", -1) != 1) throw Invalid();
        return format switch
        {
            "wdtt-plus-client" => TransferKind.Client,
            "wdtt-plus-admin-settings" => TransferKind.PlainAdminSettings,
            "wdtt-plus-transfer" => Text(json, "kind") switch
            {
                "admin-settings" => TransferKind.AdminSettings,
                "server-backup" => TransferKind.ServerBackup,
                _ => throw Invalid()
            },
            _ => throw Invalid()
        };
    }

    public static ClientTransfer DecodeClient(string value)
    {
        if (value.Length > MaxClientChars) throw Invalid();
        using var document = ParseJson(value);
        var json = document.RootElement;
        long version = Number(json, "version", -1);
        if (Text(json, "format") != "wdtt-plus-client" || version is not (1 or 2 or 3)) throw Invalid();
        bool hasLimits = json.TryGetProperty("limits", out var limits);
        if (version >= 2 && !hasLimits) throw Invalid();
        var result = new ClientTransfer
        {
            Password = Text(json, "password"), Label = Text(json, "label").Trim(),
            Hashes = NormalizeClientHashes(Text(json, "vk_hash")),
            ExpiresAt = Number(json, "expires_at", -1), CreatedAt = Number(json, "created_at", 0),
            Deactivated = Boolean(json, "deactivated"), Limits = hasLimits ? ClientLimits.Read(limits) : new()
        };
        ValidateClient(result);
        if (result.Limits.DirectionalState && version < 3) throw Invalid();
        return result;
    }

    public static string EncodeClient(ClientTransfer value)
    {
        ValidateClient(value);
        return JsonSerializer.Serialize(new { format = "wdtt-plus-client", version = value.Limits.DirectionalState ? 3 : value.Limits.HasState ? 2 : 1, created_at = value.CreatedAt,
            password = value.Password, label = value.Label.Trim(), vk_hash = NormalizeClientHashes(value.Hashes),
            expires_at = value.ExpiresAt, deactivated = value.Deactivated, limits = value.Limits.HasState ? value.Limits : null },
            new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
    }

    private static void ValidateClient(ClientTransfer value)
    {
        value.Limits.Validate();
        if (value.Password.Length != 16 || value.Password.Any(c => !PasswordAlphabet.Contains(c)) ||
            value.Label.Length > 40 || value.Label.Any(char.IsControl) || value.ExpiresAt < 0) throw Invalid();
    }
    private static string NormalizeClientHashes(string input)
    {
        string value = input.Trim();
        if (value.Length == 0) return "";
        if (value.Length > 4096 || value.Any(char.IsControl)) throw Invalid();
        return VkHashes.Normalize(value) ?? throw Invalid();
    }

    public static string Encrypt(string plaintext, ReadOnlySpan<char> password, TransferKind kind, string sourceVersion)
    {
        string envelopeKind = EnvelopeKind(kind);
        if (password.Length < 8 || Utf8.GetByteCount(plaintext) > MaxPlaintextBytes || sourceVersion.Length > 64) throw Invalid();
        byte[] plain = Utf8.GetBytes(plaintext), salt = RandomNumberGenerator.GetBytes(16), nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        using var compressed = new MemoryStream();
        try
        {
            using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(plain);
            byte[] encrypted = new byte[compressed.Length + 16];
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(nonce, compressed.GetBuffer().AsSpan(0, (int)compressed.Length), encrypted.AsSpan(0, encrypted.Length - 16), encrypted.AsSpan(encrypted.Length - 16));
            string result = JsonSerializer.Serialize(new { format = "wdtt-plus-transfer", version = 1, kind = envelopeKind,
                createdAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sourceVersion, kdf = "PBKDF2-HMAC-SHA256",
                iterations = Iterations, salt = Convert.ToBase64String(salt), iv = Convert.ToBase64String(nonce), data = Convert.ToBase64String(encrypted) });
            if (result.Length > MaxDocumentChars) throw Invalid();
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(compressed.GetBuffer()); }
    }

    public static string Decrypt(string value, ReadOnlySpan<char> password, TransferKind kind)
    {
        if (password.IsEmpty) throw Invalid();
        using var document = ParseJson(value);
        var json = document.RootElement;
        if (Text(json, "format") != "wdtt-plus-transfer" || Number(json, "version", -1) != 1 || Text(json, "kind") != EnvelopeKind(kind)) throw Invalid();
        // Android always writes this algorithm. Never honor an algorithm supplied
        // by a file. Envelope metadata is not GCM-authenticated; validate the
        // decrypted application schema separately before applying any settings.
        if (Text(json, "kdf") is not ("" or "PBKDF2-HMAC-SHA256")) throw Invalid();
        long iterations = Number(json, "iterations", 0);
        if (iterations is < 100_000 or > 1_000_000) throw Invalid();
        byte[] salt = Base64(Text(json, "salt"), 24), nonce = Base64(Text(json, "iv"), 16);
        byte[] encrypted = Base64(Text(json, "data"), MaxDocumentChars);
        if (salt.Length != 16 || nonce.Length != 12 || encrypted.Length < 16) throw Invalid();
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, (int)iterations, HashAlgorithmName.SHA256, 32);
        byte[] compressed = new byte[encrypted.Length - 16];
        using var plain = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        try
        {
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, encrypted.AsSpan(0, compressed.Length), encrypted.AsSpan(compressed.Length), compressed);
            using var gzip = new GZipStream(new MemoryStream(compressed, writable: false), CompressionMode.Decompress);
            int read;
            while ((read = gzip.Read(buffer)) > 0)
            {
                if (plain.Length + read > MaxPlaintextBytes) throw Invalid();
                plain.Write(buffer, 0, read);
            }
            return Utf8.GetString(plain.GetBuffer(), 0, (int)plain.Length);
        }
        catch (Exception error) when (error is CryptographicException or InvalidDataException or DecoderFallbackException or IOException)
        { throw Invalid(); }
        finally
        {
            CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(compressed);
            CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(plain.GetBuffer());
        }
    }

    public static async Task<string> ReadAsync(Stream input, CancellationToken token = default)
    {
        using var result = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                if (result.Length + read > MaxDocumentChars) throw Invalid();
                result.Write(buffer, 0, read);
            }
            return Clean(Utf8.GetString(result.GetBuffer(), 0, (int)result.Length));
        }
        finally { CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(result.GetBuffer()); }
    }

    internal static JsonDocument ParseJson(string value)
    {
        try
        {
            var result = JsonDocument.Parse(Clean(value), new JsonDocumentOptions { MaxDepth = 32 });
            if (result.RootElement.ValueKind == JsonValueKind.Object) return result;
            result.Dispose(); throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
    }
    public static string Clean(string input)
    {
        if (input.Length > MaxDocumentChars) throw Invalid();
        return input.TrimStart('\uFEFF').Trim();
    }
    public static string Text(JsonElement json, string key, string fallback = "") =>
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : fallback;
    public static long Number(JsonElement json, string key, long fallback)
    {
        if (!json.TryGetProperty(key, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        return fallback;
    }
    public static bool Boolean(JsonElement json, string key) => json.TryGetProperty(key, out var value) &&
        (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase));
    private static byte[] Base64(string value, int maxChars)
    {
        if (value.Length > maxChars || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '='))) throw Invalid();
        try { return Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '=')); }
        catch (FormatException) { throw Invalid(); }
    }
    private static string EnvelopeKind(TransferKind kind) => kind switch
    { TransferKind.AdminSettings => "admin-settings", TransferKind.ServerBackup => "server-backup", _ => throw Invalid() };
    private static FormatException Invalid() => new("Invalid WDTT document or password");
}

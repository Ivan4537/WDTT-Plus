using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public sealed partial class AdminBackupSnapshot
{
    public int ClientCount => clients;
    public int DeviceCount => devices;
    public bool HasOutbound => portable.ContainsKey("outbound_profile_env_b64");
    public bool HasPolicy => portable.ContainsKey("backup_policy_json_b64");
    public string SourceHost { get; private set; } = "";
    internal string RestoredMainPassword => Database().GetProperty("main_password").GetString()!;

    public static AdminBackupSnapshot ImportEncrypted(string document, ReadOnlySpan<char> password)
    {
        if (password.Length is < 8 or > 4096 || TransferDocuments.Identify(document) != TransferKind.ServerBackup) throw new InvalidDataException();
        string plaintext = TransferDocuments.Decrypt(document, password, TransferKind.ServerBackup);
        using var json = JsonDocument.Parse(plaintext, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement; Unique(root);
        if (root.GetProperty("format").GetString() != "wdtt-server-backup" || root.GetProperty("version").GetInt32() is < 2 or > 4)
            throw new InvalidDataException();
        string source = root.GetProperty("source_host").GetString() ?? "";
        if (!ConnectionLink.ValidHost(source) || !DateTimeOffset.TryParse(root.GetProperty("created_at").GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date)) throw new InvalidDataException();
        var files = new List<object>();
        foreach (var (path, prefix, limit) in Entries)
        {
            if (!root.TryGetProperty(prefix + "_b64", out var encoded) || encoded.GetString() is not { Length: > 0 } text)
            { if (path is "passwords.json" or "wg-keys.dat") throw new InvalidDataException(); continue; }
            if (text.Length > 4 * ((limit + 2) / 3)) throw new InvalidDataException();
            byte[] data = Convert.FromBase64String(text);
            try
            {
                if (data.Length > limit || Convert.ToBase64String(data) != text) throw new InvalidDataException();
                string hash = Convert.ToHexStringLower(SHA256.HashData(data));
                // Android v2 did not include an outbound hash. The encrypted
                // envelope authenticates those bytes; all other hashes are required.
                bool legacyOutbound = path == "outbound-profile.env" && root.GetProperty("version").GetInt32() == 2;
                if (!legacyOutbound && (!root.TryGetProperty(prefix + "_sha256", out var expected) ||
                    !hash.Equals(expected.GetString(), StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException();
                files.Add(new { path, mode = 384, size = data.Length, sha256 = hash, data_b64 = text });
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        var normalized = JsonSerializer.SerializeToElement(new { format = "wdtt-server-snapshot", version = 2,
            id = "19700101T000001Z-000000000000", created_at = date.ToUnixTimeSeconds(), server_version = DeployContract.ServerVersionText, reason = "manual",
            password_count = root.GetProperty("password_count").GetInt32(), device_count = root.GetProperty("device_count").GetInt32(), files });
        var snapshot = Parse(normalized, "19700101T000001Z-000000000000"); snapshot.SourceHost = source;
        snapshot.ValidateForRestore(); return snapshot;
    }
    private static readonly (string Path, string Prefix, int Limit)[] Entries =
    [ ("passwords.json", "passwords_json", 5_000_000), ("wg-keys.dat", "wg_keys_dat", 4096),
      ("outbound-profile.env", "outbound_profile_env", 2_000_000), ("backup-policy.json", "backup_policy_json", 65_536) ];

    internal byte[] RestorePayload()
    {
        ValidateForRestore();
        return JsonSerializer.SerializeToUtf8Bytes(Entries.Where(x => portable.ContainsKey(x.Prefix + "_b64")).ToDictionary(
            x => x.Path, x => new { data_b64 = portable[x.Prefix + "_b64"], sha256 = portable[x.Prefix + "_sha256"] }));
    }
    internal void ValidateForRestore()
    {
        var db = Database(); Unique(db);
        string main = db.GetProperty("main_password").GetString()!;
        if (main.Any(char.IsControl)) throw new InvalidDataException();
        // Check the primitive shapes consumed by Go, without interpreting any
        // commercial meaning or translating records into another database.
        foreach (var property in db.EnumerateObject())
        {
            if (property.Name is "admin_id" or "bot_token" or "dns" or "default_ports" or "public_ip") String(property.Value);
            if (property.Name is "max_passwords" or "admin_down_bytes" or "admin_up_bytes") Number(property.Value);
        }
        foreach (var client in db.GetProperty("passwords").EnumerateObject())
        {
            foreach (var field in client.Value.EnumerateObject())
            {
                if (field.Name is "device_id" or "label" or "vk_hash" or "ports") String(field.Value);
                if (field.Name is "expires_at" or "purge_after" or "down_bytes" or "up_bytes") Number(field.Value);
                if (field.Name == "is_deactivated" && field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException();
                if (field.Name is "traffic" or "bind_history" && field.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null)) throw new InvalidDataException();
                if (field.Name == "traffic_imports" && field.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw new InvalidDataException();
            }
        }
        foreach (var device in db.GetProperty("devices").EnumerateObject())
            if (device.Value.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (db.TryGetProperty("admin_profile", out var admin) && admin.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw new InvalidDataException();
    }
    private JsonElement Database()
    {
        byte[] data = Convert.FromBase64String(portable["passwords_json_b64"]);
        try { using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 }); return json.RootElement.Clone(); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    private static void String(JsonElement value) { if (value.ValueKind != JsonValueKind.String) throw new InvalidDataException(); }
    private static void Number(JsonElement value) { if (!value.TryGetInt64(out var number) || number < 0) throw new InvalidDataException(); }
    private static void Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>();
            foreach (var entry in value.EnumerateObject()) { if (!seen.Add(entry.Name)) throw new InvalidDataException(); Unique(entry.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var entry in value.EnumerateArray()) Unique(entry);
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Admin;

// Validated server snapshot, kept in memory until encrypted into the Android v4 format.
// No API exposes a plaintext export or writes individual files from the remote archive.
public sealed partial class AdminBackupSnapshot
{
    private readonly Dictionary<string, string> portable;
    private readonly int clients, devices;
    private readonly long created;
    private AdminBackupSnapshot(Dictionary<string, string> files, int clients, int devices, long created)
    { portable = files; this.clients = clients; this.devices = devices; this.created = created; }
    internal static AdminBackupSnapshot Parse(JsonElement root, string requestedId)
    {
        if (root.GetProperty("format").GetString() != "wdtt-server-snapshot" || root.GetProperty("id").GetString() != requestedId) throw new InvalidDataException();
        int version = root.GetProperty("version").GetInt32();
        long created = root.GetProperty("created_at").GetInt64();
        if (version is < 1 or > 3 || created <= 0 || created > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300 ||
            !Regex.IsMatch(root.GetProperty("server_version").GetString() ?? "", "\\A[0-9A-Za-z._-]{1,32}\\z") ||
            root.GetProperty("reason").GetString() is not ("manual" or "scheduled" or "enabled" or "pre_deploy" or "pre_restore")) throw new InvalidDataException();
        int count = root.GetProperty("password_count").GetInt32(), deviceCount = root.GetProperty("device_count").GetInt32();
        if (count is < 0 or > 500 || deviceCount is < 0 or > 2048) throw new InvalidDataException();
        var files = root.GetProperty("files");
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is < 2 or > 4) throw new InvalidDataException();
        var portable = new Dictionary<string, string>(); var names = new HashSet<string>(); long total = 0;
        int clients = 0, devices = 0;
        foreach (var file in files.EnumerateArray())
        {
            string path = file.GetProperty("path").GetString() ?? "";
            (string prefix, int max) = path switch
            {
                "passwords.json" => ("passwords_json", 5_000_000), "wg-keys.dat" => ("wg_keys_dat", 4096),
                "outbound-profile.env" => ("outbound_profile_env", 2_000_000), "backup-policy.json" => ("backup_policy_json", 65_536),
                _ => throw new InvalidDataException()
            };
            long size = file.GetProperty("size").GetInt64();
            string encoded = file.GetProperty("data_b64").GetString() ?? "", hash = file.GetProperty("sha256").GetString() ?? "";
            if (!names.Add(path) || file.GetProperty("mode").GetInt32() != 384 || size < 1 || size > max ||
                (total += size) > 8 * 1024 * 1024 || encoded.Length != 4 * ((size + 2) / 3) || !Regex.IsMatch(hash, "\\A[0-9a-fA-F]{64}\\z")) throw new InvalidDataException();
            byte[] decoded = Convert.FromBase64String(encoded);
            try
            {
                if (decoded.Length != size || !Convert.ToHexString(SHA256.HashData(decoded)).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                string text = new UTF8Encoding(false, true).GetString(decoded);
                switch (path)
                {
                    case "passwords.json": (clients, devices) = ValidateDatabase(text); break;
                    case "wg-keys.dat":
                        string[] keys = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        if (keys.Length != 4) throw new InvalidDataException();
                        foreach (string key in keys)
                        {
                            byte[] bytes = Convert.FromBase64String(key);
                            try { if (bytes.Length != 32) throw new InvalidDataException(); }
                            finally { CryptographicOperations.ZeroMemory(bytes); }
                        }
                        break;
                    case "backup-policy.json":
                        using (var policy = JsonDocument.Parse(text))
                        {
                            _ = AdminOperation.ConfigureBackups(policy.RootElement.GetProperty("enabled").GetBoolean(),
                                policy.RootElement.GetProperty("interval_hours").GetInt32(), policy.RootElement.GetProperty("retention_count").GetInt32());
                            if (policy.RootElement.TryGetProperty("updated_at", out var updated) && updated.GetInt64() < 0) throw new InvalidDataException();
                        }
                        break;
                    case "outbound-profile.env":
                        if (text.Contains('\0')) throw new InvalidDataException();
                        foreach (string line in text.Split('\n').Where(x => !string.IsNullOrWhiteSpace(x)))
                            if (!Regex.IsMatch(line.Split('=')[0], "\\A[A-Z][A-Z0-9_]{0,63}\\z") || !line.Contains('=')) throw new InvalidDataException();
                        break;
                }
                portable.Add(prefix + "_b64", encoded); portable.Add(prefix + "_sha256", hash.ToLowerInvariant());
            }
            finally { CryptographicOperations.ZeroMemory(decoded); }
        }
        if (!names.Contains("passwords.json") || !names.Contains("wg-keys.dat") || version >= 3 && !names.Contains("backup-policy.json") || clients != count) throw new InvalidDataException();
        return new(portable, clients, devices, created);
    }
    private static (int Clients, int Devices) ValidateDatabase(string text)
    {
        using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement;
        string main = root.GetProperty("main_password").GetString() ?? "";
        var passwords = root.GetProperty("passwords"); var devices = root.GetProperty("devices");
        if (main.Length is < 1 or > 1024 || passwords.ValueKind != JsonValueKind.Object || devices.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        var ids = new HashSet<string>(); var names = new HashSet<string>();
        foreach (var client in passwords.EnumerateObject())
        {
            if (!names.Add(client.Name) || client.Name.Length == 0 || client.Name == main || client.Value.ValueKind != JsonValueKind.Object || names.Count > 500) throw new InvalidDataException();
            if (client.Value.TryGetProperty("device_id", out var id) && !string.IsNullOrWhiteSpace(id.GetString())) ids.Add(id.GetString()!.Trim());
            if (client.Value.TryGetProperty("bind_history", out var history) && history.ValueKind != JsonValueKind.Null)
            {
                if (history.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
                foreach (var entry in history.EnumerateArray())
                {
                    string device = entry.TryGetProperty("device_id", out var d) ? d.GetString()?.Trim() ?? "" : "";
                    string status = entry.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
                    long bound = entry.TryGetProperty("bound_at", out var b) ? b.GetInt64() : 0;
                    if (device.Length > 0 && status != "denied_mismatch" && (bound > 0 || status is "active" or "unbound")) ids.Add(device);
                }
            }
        }
        return (names.Count, ids.Count);
    }
    public string Encrypt(string sourceHost, ReadOnlySpan<char> password)
    {
        if (!ConnectionLink.ValidHost(sourceHost) || password.Length is < 8 or > 4096) throw new ArgumentException();
        var document = new Dictionary<string, object> { ["format"] = "wdtt-server-backup", ["version"] = 4,
            ["created_at"] = DateTimeOffset.FromUnixTimeSeconds(created).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["source_host"] = sourceHost, ["password_count"] = clients, ["device_count"] = devices, ["owner_profile_source"] = "server" };
        foreach (var entry in portable) document.Add(entry.Key, entry.Value);
        return TransferDocuments.Encrypt(JsonSerializer.Serialize(document), password, TransferKind.ServerBackup, "Windows");
    }
    public override string ToString() => "AdminBackupSnapshot [protected]";
}

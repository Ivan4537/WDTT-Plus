using System.Globalization;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class AdminConnectionCandidate
{
    public int SourceSlot { get; init; }
    public ConnectionSettings Connection { get; init; } = new();
    public override string ToString() => $"Профиль {SourceSlot + 1}: {(Connection.Name.Length > 0 ? Connection.Name : "без названия")}";
}

// Deliberate subset import: the user selects one ordinary VPN connection from
// a decrypted Android admin export. SSH/deploy credentials, routing and opaque
// bindings are never copied into the Windows runtime or silently interpreted.
public static class AdminConnectionImport
{
    public static IReadOnlyList<AdminConnectionCandidate> Read(string plaintext)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(plaintext) > TransferDocuments.MaxPlaintextBytes) throw new FormatException();
        using var document = JsonDocument.Parse(plaintext, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || TransferDocuments.Text(root, "format") != "wdtt-plus-admin-settings" ||
            TransferDocuments.Number(root, "version", 0) != 1 || !root.TryGetProperty("profiles", out var profiles) ||
            profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() != 3) throw new FormatException("Invalid admin settings");
        var result = new List<AdminConnectionCandidate>();
        for (int slot = 0; slot < 3; slot++)
        {
            var item = profiles[slot];
            if (item.ValueKind != JsonValueKind.Object) throw new FormatException();
            if (TransferDocuments.Boolean(item, "omitted")) continue;
            string Read(string key) => TransferDocuments.Text(item, key);
            ConnectionSettings connection;
            if (TransferDocuments.Boolean(item, "wdttLinkMode") && !string.IsNullOrWhiteSpace(Read("wdttLink")))
                connection = ConnectionLink.Parse(Read("wdttLink"), allowMissingHashes: true);
            else
            {
                string peer = Read("peer").Trim(), password = Read("connectionPassword");
                if (peer.Length == 0 || password.Length == 0) continue; // unused slot
                bool ports = TransferDocuments.Boolean(item, "manualPortsEnabled");
                int Port(string key, int standard) => ports ? checked((int)TransferDocuments.Number(item, key, standard)) : standard;
                int dtls = Port("serverDtlsPort", 56000);
                int separator = peer.LastIndexOf(':');
                if (separator >= 0)
                {
                    if (!int.TryParse(peer[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out dtls)) throw new FormatException();
                    peer = peer[..separator];
                }
                string? hashes = VkHashes.Normalize(Read("vkHashes"));
                if (hashes == null) throw new FormatException();
                connection = new() { Host = peer, Password = password, Hashes = hashes, DtlsPort = dtls,
                    WgPort = Port("serverWgPort", 56001), LocalPort = Port("listenPort", 9000) };
            }
            long max = TransferDocuments.Number(item, "profileMaxWorkers", 0);
            if (max is >= 9 and <= 108 && max % 9 == 0)
                connection.MaxWorkers = connection.MaxWorkers > 0 ? Math.Min(connection.MaxWorkers, (int)max) : (int)max;
            string name = ConnectionLink.NormalizeName(Read("profileName"));
            if (name.Length > 0) connection.Name = name;
            // Validate the public link schema and Windows startup field limits.
            ConnectionLink.Build(connection);
            ProfileEdits.ValidateDraft(new Profile { Connection = connection });
            result.Add(new() { SourceSlot = slot, Connection = connection });
        }
        return result;
    }
}

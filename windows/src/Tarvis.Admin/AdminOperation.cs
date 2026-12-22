using System.Globalization;
using Tarvis.Protocol;

namespace Tarvis.Admin;

// An allowlist of the existing server operations, not a remote shell API.
public sealed partial class AdminOperation
{
    public IReadOnlyList<string> Arguments { get; }
    public bool Mutating { get; }
    // New operations are not automatically eligible for retries, even if a
    // caller mistakenly marks one as a read. Keep this list deliberately small.
    internal bool MayRetryRead => !Mutating && Name is "list" or "details" or "export-client-state" or
        "backup-status" or "backup-verify" or "backup-export";
    internal bool StoppedRead { get; private init; }
    public string Name => Arguments[0];
    private AdminOperation(bool mutating, params string[] arguments) { Mutating = mutating; Arguments = Array.AsReadOnly(arguments); }
    public static AdminOperation List() => new(false, "list");
    public static AdminOperation Presence() => new(false, "presence");
    // Recovery alone may read an explicitly stopped server. Never retry an
    // ordinary/mutating admin operation offline after a socket error.
    internal AdminOperation ForStoppedServer()
    {
        if (Mutating || Name is not ("list" or "backup-export")) throw new ArgumentException();
        return new(false, Arguments.ToArray()) { StoppedRead = true };
    }
    public static AdminOperation Backups() => new(false, "backup-status");
    public static AdminOperation Create(string label, int days, string ports = "", string hashes = "", string password = "",
        ClientLimits? limits = null, bool limitsSupported = false)
    {
        Label(label); Days(days);
        var args = new List<string> { "create", "--label", label, "--days", days.ToString(CultureInfo.InvariantCulture) };
        if (ports.Length > 0) { Ports(ports); args.AddRange(["--ports", ports]); }
        string normalized = ClientHashes(hashes);
        if (normalized.Length > 0) args.AddRange(["--vk-hash", normalized]);
        if (password.Length > 0) { _ = TransferDocuments.EncodeClient(new() { Password = password }); args.AddRange(["--client-password", password]); }
        AddLimits(args, limits ?? new(), limitsSupported);
        return new(true, args.ToArray());
    }
    public static AdminOperation Import(ClientTransfer value, string ports, bool limitsSupported = false)
    {
        _ = TransferDocuments.EncodeClient(value); Ports(ports);
        var args = new List<string> { "create", "--days", "0", "--client-password", value.Password,
            "--label", value.Label, "--vk-hash", value.Hashes, "--ports", ports,
            "--expires-at", value.ExpiresAt.ToString(CultureInfo.InvariantCulture) };
        if (value.Deactivated) args.Add("--deactivated");
        AddLimits(args, value.Limits, limitsSupported);
        return new(true, args.ToArray());
    }
    public static AdminOperation Client(string operation, string password, string value = "")
    {
        Secret(password);
        string[] args = [operation, "--password", password];
        switch (operation)
        {
            case "details": case "export-client-state": Empty(value); return new(false, args);
            case "delete": case "unbind": case "activate": case "deactivate": Empty(value); break;
            case "set-label": Label(value); args = [.. args, "--label", value]; break;
            case "set-expiry":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int days)) throw new ArgumentException();
                Days(days); args = [.. args, "--days", value]; break;
            case "set-ports": Ports(value); args = [.. args, "--ports", value]; break;
            case "set-hash":
                args = [.. args, "--vk-hash", ClientHashes(value)]; break;
            case "set-password":
                _ = TransferDocuments.EncodeClient(new() { Password = value }); args = [.. args, "--new-password", value]; break;
            default: throw new ArgumentException();
        }
        return new(true, args);
    }
    public static AdminOperation SetClientLimits(AdminClientInfo client, ClientLimits limits, bool resetQuota)
    {
        if (!client.LimitsSupported) throw new ArgumentException("Обновите сервер для управления квотой и скоростью.");
        Secret(client.Password); limits.Validate();
        if (client.LimitsRevision < 0) throw new ArgumentException();
        var args = new List<string> { "set-client-limits", "--password", client.Password,
            "--expected-revision", client.LimitsRevision.ToString(CultureInfo.InvariantCulture),
            "--quota-bytes", limits.QuotaBytes.ToString(CultureInfo.InvariantCulture),
            "--download-kbps", limits.DownloadKbps.ToString(CultureInfo.InvariantCulture),
            "--upload-kbps", limits.UploadKbps.ToString(CultureInfo.InvariantCulture) };
        if (limits.DirectionalState && client.Limits.Version < 2) throw new ArgumentException("Обновите сервер для раздельных квот.");
        AddDirectionalLimits(args,limits,false,client.Limits.Version >= 2);
        if (resetQuota) args.Add("--reset-quota");
        return new(true, args.ToArray());
    }
    private static void AddLimits(List<string> args, ClientLimits limits, bool supported)
    {
        limits.Validate();
        if (!limits.HasState) return;
        if (!supported) throw new ArgumentException("Сервер не поддерживает ограничения клиента. Обновите сервер перед переносом.");
        args.AddRange(["--quota-bytes", limits.QuotaBytes.ToString(CultureInfo.InvariantCulture),
            "--download-kbps", limits.DownloadKbps.ToString(CultureInfo.InvariantCulture),
            "--upload-kbps", limits.UploadKbps.ToString(CultureInfo.InvariantCulture),
            "--quota-used-bytes", limits.UsedBytes.ToString(CultureInfo.InvariantCulture)]);
        AddDirectionalLimits(args,limits,true);
        if (limits.QuotaHeld) args.Add("--quota-hold");
    }
    private static void AddDirectionalLimits(List<string> args, ClientLimits limits, bool usage, bool force = false)
    {
        if (!force && !limits.DirectionalState) return;
        args.AddRange(["--quota-mode",limits.QuotaMode,"--download-quota-bytes",limits.DownloadQuotaBytes.ToString(CultureInfo.InvariantCulture),"--upload-quota-bytes",limits.UploadQuotaBytes.ToString(CultureInfo.InvariantCulture)]);
        if (usage) args.AddRange(["--download-used-bytes",limits.DownloadUsedBytes.ToString(CultureInfo.InvariantCulture),"--upload-used-bytes",limits.UploadUsedBytes.ToString(CultureInfo.InvariantCulture)]);
    }
    public static string ClientHashes(string input)
    {
        if (input.Length > 4096 || VkHashes.Normalize(input) is not { } value || value.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 4)
            throw new ArgumentException("Введите до четырёх VK-хешей или ссылок звонков.");
        return value;
    }
    private static void Empty(string value) { if (value.Length > 0) throw new ArgumentException(); }
    private static void Days(int days) { if (days is < 0 or > 365) throw new ArgumentException(); }
    private static void Label(string value) { if (value.Length > 40 || value.Any(char.IsControl)) throw new ArgumentException(); }
    private static void Secret(string value) { if (value.Length is < 1 or > 1024 || value.Any(char.IsControl)) throw new ArgumentException(); }
    public static int[] Ports(string value)
    {
        var parts = value.Split(',');
        if (parts.Length != 3 || parts.Any(x => !int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > 65535)) throw new ArgumentException();
        return parts.Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    }
    public override string ToString() => "AdminOperation [protected]";
}

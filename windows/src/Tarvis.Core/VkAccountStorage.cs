using System.Security.Cryptography;
using System.Text.Json;

namespace Tarvis.Core;

public sealed class VkAccountState
{
    [System.Text.Json.Serialization.JsonRequired] public int Format { get; set; } = 1;
    public long Uid { get; set; }
    public string Name { get; set; } = "";
    public string Avatar { get; set; } = "";
    public string ApiToken { get; set; } = "";
    public long ApiExpires { get; set; }
    public bool ApiInvalid { get; set; }
    public bool WebLoginRequired { get; set; }
    public string Status { get; set; } = "";
    public long PauseUntil { get; set; }
    public int Failures { get; set; }
    public Dictionary<long, List<string>> Pools { get; set; } = [];
    public Dictionary<int, VkCallSession> Sessions { get; set; } = [];
    public HashSet<int> PendingSessions { get; set; } = [];
    public HashSet<int> ExpiredSessions { get; set; } = [];
    public Dictionary<int, long> PendingSessionTimes { get; set; } = [];
    public Dictionary<int, List<long>> SessionRecoveryAttempts { get; set; } = [];
    public long SessionRecoveredAt { get; set; }
    public Dictionary<int, string> Devices { get; set; } = [];
    public Dictionary<string, VkTurnCredentials> Turns { get; set; } = [];
    public Dictionary<string, long> CheckTimes { get; set; } = [];
    public List<VkCreateAttempt> Attempts { get; set; } = [];
    public VkAccountChallenge? Challenge { get; set; }
    public override string ToString() => "VkAccountState [protected]";
}
public sealed class VkCreateAttempt
{
    public long Owner { get; set; }
    public long SentAt { get; set; }
    public string Phase { get; set; } = "sent";
    public string Hash { get; set; } = "";
    public string Code { get; set; } = "";
    public override string ToString() => "VkCreateAttempt [protected]";
}
public sealed record VkCallSession(string Key, string Session, string Endpoint)
{ public override string ToString() => "VkCallSession [protected]"; }
public sealed record VkTurnCredentials(bool Ok, string Username, string Password, string[] Addresses, long Until, bool Cached = false,
    [property: System.Text.Json.Serialization.JsonIgnore] bool SessionRecovered = false)
{ public override string ToString() => "VkTurnCredentials [protected]"; }
public sealed record VkAccountChallenge(string Url, string Signature, long Uid, Dictionary<string, string> Parameters)
{ public override string ToString() => "VkAccountChallenge [protected]"; }
public sealed record VkAccountView(long Uid, string Name, string Avatar, string Status, string AccessIssue,
    long PauseUntil, string[] Hashes, bool CreationBlocked, bool RenewalPending, int RecoveryWaiting = 0, long SessionRecoveredAt = 0)
{ public override string ToString() => "VkAccountView [protected]"; }

public sealed class VkAccountStorage : IDisposable
{
    public static void Retire(string root, string scope)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(scope, "\\A[a-f0-9]{64}\\z")) throw new ArgumentException();
        string folder = Path.Combine(root, "vk-account", scope); BrowserProfileStorage.CheckPath(folder); Directory.CreateDirectory(folder);
        string marker = Path.Combine(folder, "logout.pending"); BrowserProfileStorage.CheckPath(marker);
        using var file = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read); file.WriteByte(1); file.Flush(true);
    }
    private readonly string folder;
    private readonly IProfileProtection protection;
    private readonly FileStream lease;
    private string StateFile => Path.Combine(folder, "account.dpapi");
    private string LogoutFile => Path.Combine(folder, "logout.pending");
    public VkAccountStorage(string root, string scope, IProfileProtection protection)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(scope, "\\A[a-f0-9]{64}\\z")) throw new ArgumentException();
        folder = Path.Combine(root, "vk-account", scope); this.protection = protection;
        try
        {
            BrowserProfileStorage.CheckPath(folder); Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "account.lock"); BrowserProfileStorage.CheckPath(path);
            lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { throw new VkAccountException("STORAGE_LOCKED"); }
    }
    public bool LogoutPending { get { BrowserProfileStorage.CheckPath(LogoutFile); return File.Exists(LogoutFile); } }
    public void BeginLogout()
    {
        BrowserProfileStorage.CheckPath(LogoutFile);
        using var file = new FileStream(LogoutFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        file.WriteByte(1); file.Flush(true);
    }
    public void CompleteLogout() { BrowserProfileStorage.CheckPath(LogoutFile); File.Delete(LogoutFile); }
    public VkAccountState Load()
    {
        byte[]? plain = null;
        try
        {
            BrowserProfileStorage.CheckPath(StateFile);
            if (!File.Exists(StateFile)) return new();
            using var file = File.OpenRead(StateFile);
            if (file.Length is < 1 or > 262144) throw new InvalidDataException();
            byte[] encrypted = new byte[file.Length]; file.ReadExactly(encrypted);
            plain = protection.Unprotect(encrypted);
            if (plain.Length > 250000) throw new InvalidDataException();
            var value = JsonSerializer.Deserialize<VkAccountState>(plain) ?? throw new InvalidDataException();
            if (value.Format != 1 || value.Uid < 0 || value.ApiToken.Length > 8192 || value.Name.Length > 256 || value.Avatar.Length > 32768 ||
                value.Sessions.Count > 64 || value.PendingSessions.Count > 64 || value.Turns.Count > 64 || value.Attempts.Count > 256 ||
                value.ExpiredSessions.Count > 64 || value.PendingSessionTimes.Count > 64 || value.SessionRecoveryAttempts.Count > 64 ||
                value.ExpiredSessions.Any(x => x is < 0 or > 4096) || value.SessionRecoveredAt < 0 ||
                value.PendingSessionTimes.Any(x => x.Key is < 0 or > 4096 || x.Value < 0) ||
                value.SessionRecoveryAttempts.Any(x => x.Key is < 0 or > 4096 || x.Value.Count > 3 || x.Value.Any(t => t < 0)))
                throw new InvalidDataException();
            if (value.Status.Length > 64 || value.Status.Any(c => !char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c) && c != '_') ||
                value.Name.Any(char.IsControl) || value.ApiToken.Any(char.IsControl) || value.Failures is < 0 or > 7 ||
                value.Sessions.Any(x => x.Key is < 0 or > 4096 || x.Value.Key.Length is < 8 or > 64 || x.Value.Session.Length is < 1 or > 8192 ||
                    x.Value.Endpoint != VkAccountPolicy.Endpoint(x.Value.Endpoint)) ||
                value.PendingSessions.Any(x => x is < 0 or > 4096) || value.Pools.Count > 256 ||
                value.Pools.Any(x => x.Key <= 0 || x.Value.Count > 4 || x.Value.Any(h => h.Length is < 1 or > 512 || h.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))) ||
                value.Attempts.Any(x => x.Owner <= 0 || x.SentAt <= 0 || x.Hash.Length > 512 ||
                    x.Phase is not ("sent" or "unknown" or "received" or "rejected" or "archived" or "acknowledged"))) throw new InvalidDataException();
            return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException or NullReferenceException or VkAccountException)
        { throw new VkAccountException("STORAGE_LOCKED"); }
        finally { if (plain != null) CryptographicOperations.ZeroMemory(plain); }
    }
    public void Save(VkAccountState value)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value);
        string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (plain.Length > 250000) throw new InvalidDataException();
            BrowserProfileStorage.CheckPath(StateFile);
            byte[] encrypted = protection.Protect(plain);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { file.Write(encrypted); file.Flush(true); }
            File.Move(temporary, StateFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        { throw new VkAccountException("STORAGE_LOCKED"); }
        finally { CryptographicOperations.ZeroMemory(plain); if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public void Dispose() => lease.Dispose();
}

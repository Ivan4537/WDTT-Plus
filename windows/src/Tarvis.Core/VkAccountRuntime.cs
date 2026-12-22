using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public interface IVkAccountNetwork : IDisposable
{
    Task<JsonElement> PostAsync(string endpoint, IReadOnlyDictionary<string, string> fields, CancellationToken token);
    Task<string> AvatarAsync(string url, CancellationToken token);
}

// One owner, one serial actor. Provider operations never run from a property,
// timer, page navigation or token-expiry observation.
public sealed class VkAccountRuntime : IAsyncDisposable
{
    private readonly VkAccountStorage storage;
    private readonly IVkAccountNetwork network;
    private readonly Func<long> clock;
    private readonly Func<int, CancellationToken, Task> delay;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly VkAccountState data;
    private string proof = "";
    private int withdrawn;
    private long avatarGeneration;
    private Task avatarWork = Task.CompletedTask;
    private VkAccountView view = new(0, "", "", "", "LOGIN_REQUIRED", 0, [], false, false);
    public event Action? Changed;
    public VkAccountView View => Volatile.Read(ref view);
    public VkAccountChallenge? Challenge => data.Challenge;
    public VkAccountRuntime(VkAccountStorage storage, IVkAccountNetwork network, Func<long>? clock = null, Func<int, CancellationToken, Task>? delay = null)
    {
        this.storage = storage; this.network = network; this.clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        this.delay = delay ?? ((milliseconds, token) => Task.Delay(milliseconds, token));
        data = storage.Load(); withdrawn = storage.LogoutPending ? 1 : 0;
        // Earlier builds called every API error a rejection. Recover the most
        // recent unresolved internal failure before offering another creation.
        bool recovered = false;
        foreach (var last in data.Attempts.GroupBy(x => x.Owner).Select(x => x.Last()))
            if (last.Phase == "rejected" && last.Code is "VK_1" or "VK_10" or "VK_13" or "VK_36")
            { last.Phase = "unknown"; recovered = true; }
        if (recovered) storage.Save(data);
        Publish();
    }
    private bool CreationBlocked => data.Attempts.Any(x => x.Owner == data.Uid && x.Phase is "sent" or "unknown");
    private string[] Pool => data.Pools.GetValueOrDefault(data.Uid, []).Concat(data.Attempts
        .Where(x => x.Owner == data.Uid && x.Phase == "received").Select(x => x.Hash)).Where(ValidHash).Distinct().Take(4).ToArray();
    private static bool ValidHash(string hash) => hash.Length is > 0 and <= 512 && hash.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    public string AccessIssue => data.Uid <= 0 ? "LOGIN_REQUIRED" : data.WebLoginRequired ? "WEB_LOGIN_REQUIRED" :
        data.ApiInvalid || data.ApiToken.Length == 0 || data.ApiExpires > 0 && data.ApiExpires <= clock() + 30000 ? "API_REFRESH_REQUIRED" : "";
    private void Publish()
    {
        Volatile.Write(ref view, new(data.Uid, data.Name, Volatile.Read(ref withdrawn) != 0 ? "" : data.Avatar, Volatile.Read(ref withdrawn) != 0 ? "LOGOUT_PENDING" : data.Status,
            AccessIssue, data.PauseUntil, Pool, CreationBlocked, data.PendingSessions.Any(x => VkSessionRecovery.Uncertain(data, x)),
            data.ExpiredSessions.Count(x => !VkSessionRecovery.Uncertain(data, x)), data.SessionRecoveredAt));
        Changed?.Invoke();
    }
    private void Save() { storage.Save(data); Publish(); }
    private void Active()
    { if (Volatile.Read(ref withdrawn) != 0 || storage.LogoutPending) throw new VkAccountException("LOGOUT_PENDING"); lifetime.Token.ThrowIfCancellationRequested(); }
    private void Account(bool pause = true)
    {
        Active();
        if (data.Uid <= 0) throw new VkAccountException("LOGIN_REQUIRED", localGate: true);
        if (VkAccountPolicy.AccountBlocks.Contains(data.Status)) throw new VkAccountException(data.Status, localGate: true);
        if (pause && data.PauseUntil > clock()) throw new VkAccountException(data.Status == "LIMITED" ? "LIMITED" : "PAUSED", localGate: true);
    }
    private void Access()
    { Account(); if (AccessIssue.Length > 0) throw new VkAccountException(AccessIssue); }
    private async Task<T> Operation<T>(Func<CancellationToken, Task<T>> action, CancellationToken token, bool preserveAccountBlock = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        await serial.WaitAsync(linked.Token);
        string priorStatus = preserveAccountBlock ? data.Status : "";
        try { var result = await action(linked.Token); data.Failures = 0; return result; }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { data.Status = VkAccountPolicy.RetainedLoginStatus(priorStatus, "VK_RESPONSE"); Save(); throw new VkAccountException("VK_RESPONSE"); }
        catch (VkAccountException e)
        {
            if (e.LocalGate) throw;
            if (e.Code is "API_REFRESH_REQUIRED" or "SESSION_EXPIRED") { data.ApiInvalid = true; data.Status = e.Code; }
            else if (e.Code == "WEB_LOGIN_REQUIRED") { data.WebLoginRequired = true; data.Status = e.Code; }
            else if (e.Code is not ("PROFILE_CHANGED" or "FOREGROUND_REQUIRED" or "CHECK_COOLDOWN" or "BUSY" or "PAUSED"))
            {
                data.Status = e.Code;
                if (e.Code is not ("CALL_UNAVAILABLE" or "LOGIN_REQUIRED" or "LOGOUT_PENDING" or "STORAGE_LOCKED" or "CREATE_BLOCKED" or "CREATE_BUDGET"))
                {
                    data.Failures = Math.Min(7, data.Failures + 1);
                    data.PauseUntil = Math.Max(data.PauseUntil, clock() + Math.Min(600000, 15000L << (data.Failures - 1)));
                    if (e.Code == "LIMITED") data.PauseUntil = Math.Max(data.PauseUntil, clock() + 60000);
                }
            }
            data.Status = VkAccountPolicy.RetainedLoginStatus(priorStatus, data.Status);
            Save(); throw;
        }
        finally { serial.Release(); }
    }
    public Task AcceptLoginAsync(string token, long uid, long expires, bool accountConfirmed, CancellationToken cancellation = default) =>
        Operation(async ct =>
        {
            Active();
            if (VkAccountPolicy.LoginRetryIssue(data.Status, data.PauseUntil, clock()) is { } pause)
                throw new VkAccountException(pause, localGate: true);
            if (uid <= 0 || token.Length is < 1 or > 8192 || token.Any(char.IsControl)) throw new VkAccountException("WEB_PROTOCOL");
            var response = await RawApi("users.get", new() { ["access_token"] = token, ["fields"] = "photo_100,has_photo" }, ct);
            var user = response.GetProperty("response").EnumerateArray().Single();
            if (user.GetProperty("id").GetInt64() != uid) throw new VkAccountException("ACCOUNT_CHANGED");
            if (data.Uid > 0 && data.Uid != uid && !accountConfirmed) throw new VkAccountException("ACCOUNT_CHANGED");
            string name = string.Join(' ', new[] { user.GetProperty("first_name").GetString(), user.GetProperty("last_name").GetString() }
                .Where(x => !string.IsNullOrWhiteSpace(x))).Trim();
            if (name.Length > 256 || name.Any(char.IsControl)) throw new VkAccountException("VK_RESPONSE");
            if (data.Uid != uid)
            { data.Sessions.Clear(); data.PendingSessions.Clear(); VkSessionRecovery.Clear(data); data.Devices.Clear(); data.Turns.Clear(); data.CheckTimes.Clear(); data.Avatar = ""; proof = ""; data.Challenge = null; }
            data.Uid = uid;
            data.Name = name;
            data.ApiToken = token; data.ApiExpires = expires; data.ApiInvalid = false; data.WebLoginRequired = false;
            proof = ""; data.Challenge = null;
            data.Status = ""; data.Failures = 0; data.PauseUntil = 0; data.CheckTimes.Clear(); Save();
            string photoUrl = VkAvatarImage.PhotoUrl(user);
            long generation = ++avatarGeneration;
            if (photoUrl.Length == 0) { data.Avatar = ""; Save(); }
            else avatarWork = LoadAvatarAsync(photoUrl, uid, generation);
            return true;
        }, cancellation, preserveAccountBlock: true);

    private async Task LoadAvatarAsync(string url, long uid, long generation)
    {
        try
        {
            string avatar = await network.AvatarAsync(url, lifetime.Token);
            await serial.WaitAsync(lifetime.Token);
            try
            {
                if (generation != avatarGeneration || data.Uid != uid || Volatile.Read(ref withdrawn) != 0 || storage.LogoutPending) return;
                data.Avatar = avatar; Save();
            }
            finally { serial.Release(); }
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or VkAccountException) { }
    }

    private Task<JsonElement> Api(string method, Dictionary<string, string> fields, CancellationToken token)
    { fields["access_token"] = data.ApiToken; return RawApi(method, fields, token); }
    private async Task<JsonElement> RawApi(string method, Dictionary<string, string> fields, CancellationToken token)
    {
        Active();
        if (method is not ("users.get" or "calls.start" or "calls.getSettings" or "messages.getCallToken" or "messages.getCallPreview")) throw new ArgumentException();
        string signature = VkAccountPolicy.Hash(method + JsonSerializer.Serialize(new SortedDictionary<string, string>(fields.Where(x => x.Key != "access_token").ToDictionary())));
        if (data.Challenge is { } challenge && challenge.Uid == data.Uid && challenge.Signature == signature && proof.Length > 0)
        {
            foreach (var pair in challenge.Parameters) fields[pair.Key] = pair.Value;
            fields["captcha_key"] = ""; fields["success_token"] = proof;
            proof = ""; data.Challenge = null; Save(); // consume BEFORE the bounded request, without a replay loop
        }
        fields["v"] = method == "calls.start" ? VkAccountPolicy.CreateApiVersion : VkAccountPolicy.ApiVersion;
        string endpoint = VkAccountPolicy.Api + method + (method == "calls.start" ? "" : "?client_id=51542479");
        var result = await network.PostAsync(endpoint, fields, token);
        Active();
        if (result.TryGetProperty("error", out var error))
        {
            if (result.TryGetProperty("response", out _)) throw new VkAccountException("VK_RESPONSE");
            string code = VkAccountPolicy.ProviderError(error);
            if (code == "CAPTCHA_REQUIRED")
            {
                proof = ""; data.Challenge = ParseChallenge(error, signature, data.Uid); Save();
                if (data.Challenge == null) code = "CAPTCHA_UNAVAILABLE";
            }
            throw new VkAccountException(code);
        }
        return result;
    }
    private async Task<JsonElement> Sdk(VkCallSession session, string method, Dictionary<string, string> fields, CancellationToken token)
    {
        Active();
        if (method is not ("auth.anonymLogin" or "vchat.joinConversationByLink")) throw new ArgumentException();
        fields["method"] = method; fields["format"] = "JSON"; fields["application_key"] = session.Key;
        if (session.Session.Length > 0) fields["session_key"] = session.Session;
        var result = await network.PostAsync(VkAccountPolicy.Endpoint(session.Endpoint), fields, token); Active();
        if (result.TryGetProperty("error", out var error) || result.TryGetProperty("error_code", out _))
            throw new VkAccountException(VkAccountPolicy.ProviderError(error.ValueKind == JsonValueKind.Object ? error : result, sdk: true));
        return result;
    }
    private static VkAccountChallenge? ParseChallenge(JsonElement error, string signature, long uid)
    {
        string url = error.TryGetProperty("redirect_uri", out var u) ? u.GetString() ?? "" : "";
        string sid = error.TryGetProperty("captcha_sid", out var s) ? s.ToString() : "";
        if (!VkAccountPolicy.TrustedPage(url) || !Regex.IsMatch(new Uri(url).AbsolutePath, "captcha|not_robot", RegexOptions.IgnoreCase) ||
            !Regex.IsMatch(sid, "\\A[A-Za-z0-9_-]{1,256}\\z")) return null;
        Dictionary<string, string> parameters = new() { ["captcha_sid"] = sid };
        foreach (string key in new[] { "captcha_ts", "captcha_attempt" })
            if (error.TryGetProperty(key, out var item))
            { if (!Regex.IsMatch(item.ToString(), "\\A[0-9]{1,20}\\z")) return null; parameters[key] = item.ToString(); }
        return new(url, signature, uid, parameters);
    }

    public Task<VkTurnCredentials> CredentialsAsync(string hash, int group, bool check = false, CancellationToken token = default) => Operation(async ct =>
    {
        if (!ValidHash(hash) || group is < 0 or > 4096) throw new ArgumentException();
        Account(pause: false);
        if (check)
        {
            string digest = VkAccountPolicy.Hash(hash);
            long last = data.CheckTimes.GetValueOrDefault(digest);
            if (last > 0 && clock() - last < 30000) throw new VkAccountException("CHECK_COOLDOWN");
            data.CheckTimes[digest] = clock(); Save();
        }
        string key = VkAccountPolicy.Hash(hash) + ":" + group;
        if (data.Turns.TryGetValue(key, out var cached) && cached.Until > clock() + 60000)
        { if (data.Status.Length > 0) { data.Status = ""; Save(); } return cached with { Cached = true, SessionRecovered = false }; }
        Account();
        bool renewed = false;
        if (VkSessionRecovery.Uncertain(data, group)) throw new VkAccountException("SESSION_RENEW_REQUIRED", localGate: true);
        async Task<VkCallSession> ObtainSession()
        {
            VkSessionRecovery.Check(data, group, clock());
            Access();
            if (data.Sessions.Count >= 64) throw new VkAccountException("LIMITED");
            var settings = (await Api("calls.getSettings", [], ct)).GetProperty("response").GetProperty("settings");
            string publicKey = settings.GetProperty("public_key").GetString() ?? "";
            if (!Regex.IsMatch(publicKey, "\\A[A-Z0-9]{8,64}\\z")) throw new VkAccountException("VK_RESPONSE");
            var response = (await Api("messages.getCallToken", new() { ["env"] = "production" }, ct)).GetProperty("response");
            string callToken = response.GetProperty("token").GetString() ?? "";
            if (callToken.Length is < 1 or > 8192) throw new VkAccountException("VK_RESPONSE");
            string endpoint = VkAccountPolicy.Endpoint(response.TryGetProperty("api_base_url", out var api) ? api.GetString() ?? "" : "");
            if (!data.Devices.TryGetValue(group, out var device)) data.Devices[group] = device = Guid.NewGuid().ToString("D");
            VkSessionRecovery.Begin(data, group, clock()); Save();
            JsonElement login;
            try
            {
                login = await Sdk(new(publicKey, "", endpoint), "auth.anonymLogin", new()
                {
                    ["session_data"] = JsonSerializer.Serialize(new { version = 3, device_id = device, client_type = "SDK_JS", client_version = 1.1, auth_token = callToken })
                }, ct);
            }
            catch (VkAccountException e) when (e.LocalGate && e.Code == "NETWORK_REQUIRED")
            { VkSessionRecovery.NotDispatched(data, group); Save(); throw; }
            catch (VkAccountException e) when (e.Code is "SESSION_EXPIRED" or "CAPTCHA_REQUIRED" or "CAPTCHA_UNAVAILABLE" or "LIMITED" or "ACCOUNT_RESTRICTED" or "SDK_104" or "SDK_401")
            {
                data.PendingSessions.Remove(group); data.PendingSessionTimes.Remove(group); Save();
                if (e.Code == "SESSION_EXPIRED") throw new VkAccountException("API_REFRESH_REQUIRED");
                throw;
            }
            string sessionKey = login.GetProperty("session_key").GetString() ?? "";
            if (sessionKey.Length is < 1 or > 8192) throw new VkAccountException("VK_RESPONSE");
            var created = new VkCallSession(publicKey, sessionKey, endpoint); data.Sessions[group] = created;
            VkSessionRecovery.Accepted(data, group); Save(); return created;
        }
        if (!data.Sessions.TryGetValue(group, out var session))
        { renewed = data.ExpiredSessions.Contains(group); session = await ObtainSession(); }
        Task<JsonElement> Join(VkCallSession current) => Sdk(current, "vchat.joinConversationByLink", new()
            { ["joinLink"] = hash, ["isVideo"] = "false", ["protocolVersion"] = VkAccountPolicy.CallProtocolVersion, ["capabilities"] = "0" }, ct);
        JsonElement joined;
        try { joined = await Join(session); }
        catch (VkAccountException e) when (e.Code == "SESSION_EXPIRED")
        {
            VkSessionRecovery.Expired(data, group); Save();
            session = await ObtainSession(); renewed = true;
            try { joined = await Join(session); }
            catch (VkAccountException second) when (second.Code == "SESSION_EXPIRED")
            { VkSessionRecovery.Expired(data, group); Save(); throw new VkAccountException("SESSION_RECOVERY_WAIT", localGate: true); }
        }
        VkSessionRecovery.Accepted(data, group); Save();
        var turn = joined.GetProperty("turn_server");
        string username = turn.GetProperty("username").GetString() ?? "", password = turn.GetProperty("credential").GetString() ?? "";
        string[] urls = turn.GetProperty("urls").EnumerateArray().Select(x => VkAccountPolicy.TurnAddress(x.GetString() ?? "")).OfType<string>().Take(32).ToArray();
        if (username.Length is < 1 or > 4096 || password.Length is < 1 or > 8192 || (username + password).Any(char.IsControl) || urls.Length == 0)
            throw new VkAccountException("VK_RESPONSE");
        long until = long.TryParse(username.Split(':')[0], out long seconds) && seconds <= long.MaxValue / 1000 ? seconds * 1000 : 0;
        if (until <= clock() || until > clock() + 86400000) until = clock() + 480000;
        if (renewed) data.SessionRecoveredAt = clock();
        var result = new VkTurnCredentials(true, username, password, urls, until, SessionRecovered: renewed);
        if (data.Turns.Count >= 64) data.Turns.Remove(data.Turns.Keys.First());
        data.Turns[key] = result; data.Status = ""; Save(); return result;
    }, token);

    public Task<string[]> CreateCallsAsync(Func<bool> foreground, bool replace = false, CancellationToken token = default, bool resumeUnknown = false) => Operation(async ct =>
    {
        Account(); if (!foreground()) throw new VkAccountException("FOREGROUND_REQUIRED");
        if (CreationBlocked && !resumeUnknown) throw new VkAccountException("CREATE_BLOCKED");
        if (!replace && Pool.Length == VkAccountPolicy.MaximumCalls)
        { if (resumeUnknown) AcknowledgeUnknown(); return Pool; }
        Access();
        if (resumeUnknown) AcknowledgeUnknown();
        long owner = data.Uid;
        if (replace)
        { foreach (var item in data.Attempts.Where(x => x.Owner == owner && x.Phase == "received")) item.Phase = "archived"; data.Pools.Remove(owner); Save(); }
        var hashes = Pool.ToList();
        while (hashes.Count < 4)
        {
            await delay(VkAccountPolicy.SpacingMilliseconds, ct); Active();
            if (!foreground() || data.Uid != owner) throw new VkAccountException("FOREGROUND_REQUIRED");
            data.Attempts.RemoveAll(x => x.Phase is not ("sent" or "unknown" or "received") && clock() - x.SentAt >= 86400000);
            if (data.Attempts.Count(x => x.Owner == owner && clock() - x.SentAt < VkAccountPolicy.CreationWindowMilliseconds) >= VkAccountPolicy.CreationWindowLimit) throw new VkAccountException("CREATE_BUDGET");
            long last = data.Attempts.Where(x => x.Owner == owner).Select(x => x.SentAt).DefaultIfEmpty().Max();
            if (clock() < last || clock() - last < 1500) throw new VkAccountException("BUSY");
            var attempt = new VkCreateAttempt { Owner = owner, SentAt = clock() }; data.Attempts.Add(attempt); Save();
            try
            {
                string hash = VkAccountPolicy.CreatedHash(await Api("calls.start", [], ct));
                if (hashes.Contains(hash)) throw new VkAccountException("CREATE_UNKNOWN");
                attempt.Hash = hash; attempt.Phase = "received"; Save();
                hashes.Add(hash); data.Pools[owner] = hashes.ToList(); Save();
            }
            catch (VkAccountException e) when (VkAccountPolicy.DefinitiveCreationRejection(e.Code))
            { attempt.Phase = "rejected"; attempt.Code = e.Code; Save(); throw; }
            catch (VkAccountException e) when (e.Code is "VK_1" or "VK_10" or "VK_13" or "VK_36")
            { attempt.Phase = "unknown"; attempt.Code = e.Code; Save(); throw; }
            catch (Exception)
            { attempt.Phase = "unknown"; Save(); throw new VkAccountException("CREATE_UNKNOWN"); }
        }
        // Do not display a persisted rejection next to a successfully obtained set.
        data.Status = ""; data.Failures = 0; data.PauseUntil = 0; Save();
        return hashes.ToArray();
    }, token);

    private void AcknowledgeUnknown()
    {
        // Explicit continuation permits a new request, not a replay of the old one.
        // The unknown request remains in the hourly budget across restarts.
        foreach (var x in data.Attempts.Where(x => x.Owner == data.Uid && x.Phase is "sent" or "unknown")) x.Phase = "acknowledged";
        data.Status = ""; Save();
    }
    public Task AllowRenewalAsync(CancellationToken token = default) => Operation(ct =>
    {
        Account(pause: false);
        if (data.Status == "LIMITED" && data.PauseUntil > clock()) throw new VkAccountException("LIMITED", localGate: true);
        VkSessionRecovery.RequireRetryPause(data, clock());
        // Legacy pending entries can retain a working session. Keep it for a
        // normal join probe instead of discarding it when another reply was lost.
        data.PendingSessions.Clear(); data.PendingSessionTimes.Clear(); data.CheckTimes.Clear();
        data.Status = ""; data.PauseUntil = 0; Save(); return Task.FromResult(true);
    }, token);
    public Task AcceptChallengeAsync(string success, CancellationToken token = default) => Operation(ct =>
    {
        Active(); if (data.Challenge == null || data.Challenge.Uid != data.Uid || !Regex.IsMatch(success, "\\A[A-Za-z0-9._~+/=-]{1,8192}\\z")) throw new VkAccountException("CAPTCHA_REQUIRED");
        proof = success; data.Status = ""; data.PauseUntil = 0; Save(); return Task.FromResult(true);
    }, token);
    // Presentation reset only; no provider request, token refresh or backoff reset.
    public Task OpenMenuAsync(CancellationToken token = default) => Operation(ct =>
    {
        if (storage.LogoutPending) { Volatile.Write(ref withdrawn, 1); Publish(); }
        if (data.Status is "NETWORK" or "NETWORK_REQUIRED" or "NETWORK_DNS" or "NETWORK_CHANGED" or "NETWORK_BLOCKED" or "TIMEOUT" or "TLS" or "WEB_RENDER" or "WEB_PROTOCOL")
        { data.Status = ""; Save(); }
        return Task.FromResult(true);
    }, token);
    public void BeginLogout()
    {
        storage.BeginLogout(); Volatile.Write(ref withdrawn, 1); Interlocked.Increment(ref avatarGeneration);
        // This fence may arrive while the serial operation is awaiting I/O.
        // Use the immutable published view instead of enumerating actor state.
        Volatile.Write(ref view, View with { Avatar = "", Status = "LOGOUT_PENDING" }); Changed?.Invoke();
    }
    public async Task FinishLogoutAsync(CancellationToken token = default)
    {
        BeginLogout(); await serial.WaitAsync(token);
        try
        {
            data.Uid = 0; data.Name = ""; data.Avatar = ""; data.ApiToken = ""; data.ApiExpires = 0; data.ApiInvalid = false; data.WebLoginRequired = false;
            data.Sessions.Clear(); data.PendingSessions.Clear(); VkSessionRecovery.Clear(data); data.Devices.Clear(); data.Turns.Clear(); data.CheckTimes.Clear(); data.Challenge = null; proof = "";
            data.Status = "LOGIN_REQUIRED"; data.PauseUntil = 0; data.Failures = 0; Save();
            // Browser cookie deletion must finish before the caller acknowledges the durable marker.
        }
        finally { serial.Release(); }
    }
    public void CompleteLogout() { storage.CompleteLogout(); Volatile.Write(ref withdrawn, 0); Publish(); }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); await avatarWork; await serial.WaitAsync();
        try { network.Dispose(); storage.Dispose(); }
        finally { serial.Release(); lifetime.Dispose(); }
    }
}

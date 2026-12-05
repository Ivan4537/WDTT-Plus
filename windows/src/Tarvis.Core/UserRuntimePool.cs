namespace Tarvis.Core;

public sealed class OtherWindowsUserActiveException() : InvalidOperationException("Another Windows account owns the connection");

// Each authenticated Windows account gets its own transport state and secrets.
// Reserve mutations before awaiting them: two idle accounts cannot both start.
public sealed class UserRuntimePool<T>(Func<T> create, Func<T, bool> usesNetwork) where T : class
{
    private sealed class Entry(T runtime) { public T Runtime { get; } = runtime; public int Pending; public HashSet<int> Sessions { get; } = []; }
    private readonly object sync = new();
    private readonly Dictionary<string, Entry> users = new(StringComparer.Ordinal);
    public void Add(string user, T runtime) { lock (sync) users.Add(user, new(runtime)); }
    private Entry Get(string user)
    {
        if (string.IsNullOrEmpty(user)) throw new ArgumentException(nameof(user));
        if (!users.TryGetValue(user, out var entry)) users.Add(user, entry = new(create()));
        return entry;
    }
    public T ForUser(string user) { lock (sync) return Get(user).Runtime; }
    public T[] All() { lock (sync) return users.Values.Select(x => x.Runtime).ToArray(); }
    public void RegisterSession(string user, int session) { lock (sync) Get(user).Sessions.Add(session); }
    public bool HasSessions(string user) { lock (sync) return Get(user).Sessions.Count > 0; }
    public string[] EndSession(int session)
    {
        lock (sync) return users.Where(x => x.Value.Sessions.Remove(session) && x.Value.Sessions.Count == 0).Select(x => x.Key).ToArray();
    }
    public bool OtherUserBusy(string user)
    {
        lock (sync) return users.Any(x => x.Key != user && (x.Value.Pending > 0 || usesNetwork(x.Value.Runtime)));
    }
    public Lease Enter(string user, string operation)
    {
        lock (sync)
        {
            var entry = Get(user);
            bool mutation = operation is not ("status" or "networks" or "captcha" or "proxy_details" or "probe" or "vk_turn");
            if (mutation && operation != "disconnect" && OtherUserBusy(user)) throw new OtherWindowsUserActiveException();
            bool reserved = mutation && (operation != "disconnect" || entry.Pending > 0 || usesNetwork(entry.Runtime));
            if (reserved) entry.Pending++;
            return new(entry.Runtime, () => { lock (sync) { if (reserved) entry.Pending--; } });
        }
    }
    public sealed class Lease(T runtime, Action release) : IDisposable
    {
        private Action? end = release;
        public T Runtime { get; } = runtime;
        public void Dispose() => Interlocked.Exchange(ref end, null)?.Invoke();
    }
}

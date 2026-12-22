namespace Tarvis.Core;

// Persisted technical-session budget. This policy never creates or replaces a call.
public static class VkSessionRecovery
{
    public static bool Uncertain(VkAccountState data, int group) => data.PendingSessions.Contains(group) && !data.Sessions.ContainsKey(group);
    private static List<long> Recent(VkAccountState data, int group, long now) =>
        data.SessionRecoveryAttempts.GetValueOrDefault(group, []).Where(x => x > now - 600000).TakeLast(3).ToList();
    public static void Check(VkAccountState data, int group, long now)
    {
        var groups = data.Sessions.Keys.Concat(data.PendingSessions).Concat(data.ExpiredSessions).ToHashSet();
        if (!groups.Contains(group) && groups.Count >= 64) throw new VkAccountException("LIMITED", localGate: true);
        if (Uncertain(data, group)) throw new VkAccountException("SESSION_RENEW_REQUIRED", localGate: true);
        if (!data.ExpiredSessions.Contains(group)) return;
        var recent = Recent(data, group, now);
        if (recent.Count >= 3 || recent.Count > 0 && now - recent[^1] < 60000)
            throw new VkAccountException("SESSION_RECOVERY_WAIT", localGate: true);
    }
    public static void Expired(VkAccountState data, int group)
    { data.Sessions.Remove(group); data.PendingSessions.Remove(group); data.ExpiredSessions.Add(group); }
    public static void Begin(VkAccountState data, int group, long now)
    {
        Check(data, group, now);
        if (data.ExpiredSessions.Contains(group))
        { var recent = Recent(data, group, now); recent.Add(now); data.SessionRecoveryAttempts[group] = recent; }
        data.PendingSessions.Add(group); data.PendingSessionTimes[group] = now;
    }
    public static void Accepted(VkAccountState data, int group)
    { data.PendingSessions.Remove(group); data.PendingSessionTimes.Remove(group); data.ExpiredSessions.Remove(group); }
    public static void NotDispatched(VkAccountState data, int group)
    {
        if (data.PendingSessionTimes.TryGetValue(group, out long at) &&
            data.SessionRecoveryAttempts.TryGetValue(group, out var recent) && recent.Count > 0 && recent[^1] == at)
            recent.RemoveAt(recent.Count - 1);
        data.PendingSessions.Remove(group); data.PendingSessionTimes.Remove(group);
    }
    public static void RequireRetryPause(VkAccountState data, long now)
    {
        if (data.PendingSessions.Any(x => data.PendingSessionTimes.TryGetValue(x, out long at) && now - at < 30000))
            throw new VkAccountException("SESSION_RETRY_WAIT", localGate: true);
    }
    public static void Clear(VkAccountState data)
    { data.ExpiredSessions.Clear(); data.PendingSessionTimes.Clear(); data.SessionRecoveryAttempts.Clear(); data.SessionRecoveredAt = 0; }
}

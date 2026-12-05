using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record TrafficCounters(long Sequence, long ElapsedMilliseconds, long Downloaded, long Uploaded)
{
    private static readonly Regex Pattern = new(@"\ATRAFFIC_COUNTERS_V1\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,18})\|(0|[1-9][0-9]{0,18})\|(0|[1-9][0-9]{0,18})\z");
    public static TrafficCounters? Parse(string line)
    {
        var m = Pattern.Match(line);
        return m.Success && long.TryParse(m.Groups[1].Value, out var seq) && long.TryParse(m.Groups[2].Value, out var elapsed) &&
            long.TryParse(m.Groups[3].Value, out var down) && long.TryParse(m.Groups[4].Value, out var up)
            ? new(seq, elapsed, down, up) : null;
    }
}

// Owned by the service, not the window. Closing/reopening the UI cannot reset a
// session. A child restart retains totals; a new explicit connection resets them.
public sealed class SessionTraffic
{
    private Guid session;
    private long startedAt, revision, downloaded, uploaded, sampledAt;
    private TrafficCounters? previous;
    private decimal? downloadRate, uploadRate;

    public void Reset(long now)
    {
        session = Guid.NewGuid(); startedAt = now; downloaded = uploaded = sampledAt = 0;
        EndProcess();
    }
    public void EndProcess() { previous = null; downloadRate = uploadRate = null; revision++; }

    public bool Apply(TrafficCounters value, long now)
    {
        if (session == Guid.Empty || value.Sequence <= 0 || value.ElapsedMilliseconds <= 0 || value.Downloaded < 0 || value.Uploaded < 0 ||
            previous is { } p && (value.Sequence <= p.Sequence || value.ElapsedMilliseconds <= p.ElapsedMilliseconds || value.Downloaded < p.Downloaded || value.Uploaded < p.Uploaded)) return false;
        long down = value.Downloaded - (previous?.Downloaded ?? 0), up = value.Uploaded - (previous?.Uploaded ?? 0);
        // Reject corrupted counters without overflowing or corrupting the session.
        if (down > long.MaxValue - downloaded || up > long.MaxValue - uploaded) return false;
        downloaded += down; uploaded += up;
        long elapsed = value.ElapsedMilliseconds - (previous?.ElapsedMilliseconds ?? 0);
        downloadRate = down * 8000m / elapsed; uploadRate = up * 8000m / elapsed;
        previous = value; sampledAt = now; revision++; return true;
    }
    public SessionTrafficSnapshot? Snapshot(bool ready, long now)
    {
        if (session == Guid.Empty) return null;
        bool live = ready && previous != null && now >= sampledAt && now - sampledAt <= 4000;
        return new(session, revision, startedAt, downloaded, uploaded, live ? downloadRate : null, live ? uploadRate : null, sampledAt);
    }

    public static ServiceSnapshot PreserveLatest(ServiceSnapshot? current, ServiceSnapshot incoming)
    {
        if (current?.InstanceId == incoming.InstanceId && current.Generation == incoming.Generation &&
            current.State == incoming.State && current.Traffic is { } old && incoming.Traffic is { } next &&
            old.SessionId == next.SessionId && old.Revision > next.Revision) return incoming with { Traffic = old };
        return incoming;
    }
}

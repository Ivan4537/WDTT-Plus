using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class RuntimeTelemetryTracker
{
    private WorkerTelemetry? current;
    public const int LifetimeSeconds = 5;

    public static bool Valid(WorkerTelemetry value) => value.Sequence > 0 && value.SampledAt > 0 &&
        value.Requested is >= 9 and <= 108 && value.Requested % 9 == 0 && value.Registered >= 0 &&
        value.Registered <= value.Requested && value.Eligible >= 0 && value.Eligible <= value.Registered &&
        (value.ServerVersionState == "reported" && value.ServerVersion is >= 1 and <= 9999 ||
            value.ServerVersionState is "unknown" or "conflict" && value.ServerVersion == null);

    public static bool Fresh(WorkerTelemetry value, long now) => Valid(value) && value.SampledAt >= now - LifetimeSeconds && value.SampledAt <= now + 5;

    public bool Apply(WorkerTelemetry value, long now)
    {
        if (!Fresh(value, now) || current != null && value.Sequence <= current.Sequence) return false;
        current = value; return true;
    }

    public void Reset() => current = null;

    public static ServiceSnapshot PreserveLatestSnapshot(ServiceSnapshot? current, ServiceSnapshot incoming, long now)
    {
        if (current == null || current.InstanceId != incoming.InstanceId || current.Generation != incoming.Generation ||
            current.TransportEpoch != incoming.TransportEpoch || current.State != incoming.State || current.Workers == null) return incoming;
        if (incoming.Workers != null && incoming.Workers.Sequence >= current.Workers.Sequence) return incoming;
        return incoming with { Workers = Fresh(current.Workers, now) ? current.Workers : null };
    }

    public WorkerTelemetry? Snapshot(string state, long now) => current != null && Fresh(current, now) &&
        state is "connecting" or "proxy_ready" or "vpn_ready" or "waiting_network" or "suspended"
            ? current with { Eligible = state is "proxy_ready" or "vpn_ready" ? current.Eligible : 0 } : null;
}

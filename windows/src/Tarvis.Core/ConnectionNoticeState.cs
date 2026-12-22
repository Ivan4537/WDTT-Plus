using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record ConnectionNotice(string Text, string Level = "info", string Code = "ok");

// Tracks only connection messages. A save/import message or a user dismissal
// releases ownership; polling must not replace that message or reopen it.
public sealed class ConnectionNoticeState
{
    private bool ownsMessage;
    private string lastTraffic = "";
    private Guid trafficInstance;
    private long trafficGeneration;
    private string lastIssue = "";
    private Guid? previousInstance;
    private long previousGeneration;
    private (Guid Instance, long Generation, string State)? rejectedRequest;

    public ConnectionNotice Begin(string text, ServiceSnapshot? previous = null)
    {
        ownsMessage = true; lastIssue = ""; rejectedRequest = null;
        previousInstance = previous?.InstanceId; previousGeneration = previous?.Generation ?? 0;
        return new(text);
    }

    public void Release() => ownsMessage = false;

    public ConnectionNotice? Update(ServiceSnapshot value, bool ok = true, string code = "ok", bool requestPending = false)
    {
        // Ignore the old connection while preparing a start, but follow a new
        // generation immediately, even if its RPC reply has not arrived yet.
        if (requestPending && (previousInstance == null ||
            value.InstanceId == previousInstance && value.Generation <= previousGeneration)) return null;
        // A rejected start does not create a new runtime. Its next successful
        // status reply is not recovery: keep the explanation and action visible.
        if (ok && rejectedRequest == (value.InstanceId, value.Generation, value.State) && value.PendingCaptchas == 0 && !TrafficAvailability.Blocked(value.TrafficStatus)) return null;
        rejectedRequest = !ok && (code.StartsWith("sharing_", StringComparison.Ordinal) || value.State is not ("error" or "user_interaction_required" or "vpn_conflict"))
            ? (value.InstanceId, value.Generation, value.State) : null;
        if (trafficInstance != value.InstanceId || trafficGeneration != value.Generation) lastTraffic = "";
        string trafficKey = $"{value.InstanceId}:{value.Generation}:{value.TrafficStatus}";
        if (ok && value.PendingCaptchas == 0 && value.State is "vpn_ready" or "proxy_ready" && TrafficAvailability.Blocked(value.TrafficStatus))
        {
            if (lastTraffic == trafficKey) return null;
            lastTraffic = trafficKey; trafficInstance = value.InstanceId; trafficGeneration = value.Generation; ownsMessage = true;
            return new(TrafficAvailability.Message(value.TrafficStatus)!, "warning");
        }
        if (ok && value.PendingCaptchas == 0 && lastTraffic.Length > 0 && value.TrafficStatus == "available" && value.State is "vpn_ready" or "proxy_ready")
        {
            lastTraffic = ""; ownsMessage = false; return new(TrafficAvailability.Message("available")!);
        }
        if (value.TrafficStatus.Length == 0) lastTraffic = "";
        if (TeamsDiagnostics.Current(value) is { } teams)
        {
            string key = $"teams:{value.InstanceId}:{value.Generation}:{teams.Group}:{teams.Stage}:{teams.Code}:{teams.Retrying}";
            if (lastIssue == key) return null;
            lastIssue = key; ownsMessage = true;
            return new(TeamsDiagnostics.Message(teams), "warning", "vk_teams_" + teams.Code);
        }
        if (!ok || value.PendingCaptchas > 0 || value.State is "error" or "user_interaction_required" or "vpn_conflict")
        {
            string vkIssue = VkConnectionIssue.FromSnapshot(value);
            string key = $"{value.InstanceId}:{value.Generation}:{value.State}:{value.PendingCaptchas}:{ok}:{code}:{vkIssue}";
            if (lastIssue == key) return null;
            lastIssue = key; ownsMessage = true;
            if (vkIssue.Length > 0) return new(VkConnectionIssue.Message(vkIssue), "warning", "vk_account_" + vkIssue);
            return new(!ok && (code.StartsWith("sharing_", StringComparison.Ordinal) || code is "proxy_firewall" or "proxy_firewall_policy" or "proxy_network_unavailable") ? StatusText.Error(code) :
                value.State == "error" ? ConnectionPresentation.Failure(value) :
                !ok ? StatusText.Error(code) : ConnectionPresentation.Summary(value), value.State == "error" ? "error" : "warning", code);
        }

        if (ok && value.Sharing is { State: "error", Code.Length: > 0 } sharing)
        {
            string key = $"sharing:{value.InstanceId}:{value.Generation}:{sharing.LeaseId}:{sharing.Code}";
            if (lastIssue == key) return null;
            lastIssue = key; ownsMessage = true;
            return new(VpnSharingPolicy.Message(sharing.Code), "warning", sharing.Code);
        }

        int skipped = RoutingDiagnostics.SkippedCount(value);
        if (skipped > 0)
        {
            string key = $"routing:{value.InstanceId}:{value.Generation}:{skipped}";
            if (lastIssue == key) return null;
            lastIssue = key; ownsMessage = true;
            return new(RoutingDiagnostics.PartialMessage(skipped), "warning", "routing_no_ipv4");
        }

        lastIssue = "";
        if (!ownsMessage) return null;
        if (value.State is "vpn_ready" or "proxy_ready" or "disconnected" or "hash_check_complete")
        {
            ownsMessage = false;
            return new("");
        }
        return new(ConnectionPresentation.Summary(value));
    }
}

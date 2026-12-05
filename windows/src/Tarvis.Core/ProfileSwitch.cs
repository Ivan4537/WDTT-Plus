using Tarvis.Protocol;

namespace Tarvis.Core;

public static class ProfileSwitch
{
    public static bool HasConnection(ServiceSnapshot? value) => value is { Slot: >= 0 and < 3, Mode: "vpn" or "auto" or "socks5" or "http" } &&
        !HashCheckPresentation.HasResults(value) && value.State is
            "connecting" or "proxy_ready" or "vpn_ready" or "waiting_network" or "suspended" or
            "trusted_network" or "trusted_resume_required" or "user_interaction_required";

    public static bool ShouldReconnect(ServiceSnapshot? value, int selectedSlot) =>
        selectedSlot is >= 0 and < 3 && HasConnection(value) && value!.Slot != selectedSlot;

    // Evaluated by the service while holding its stop/start gate. Readiness and
    // telemetry may change without replacing the operation; a stop, new start
    // or service restart must invalidate a prepared replacement.
    public static bool CanReplace(RuntimeExpectation expected, ServiceSnapshot current, bool hasDesired) =>
        expected.InstanceId != Guid.Empty && expected.Generation >= 0 &&
        expected.InstanceId == current.InstanceId && expected.Generation == current.Generation &&
        (hasDesired ? HasConnection(current) : current.State is
            "disconnected" or "error" or "vpn_conflict" or "hash_check_complete" or "user_interaction_required");

    public static string TargetProblem(Profile profile)
    {
        string missing = ConnectionPresentation.Missing(profile, requireHashes: true);
        if (missing.Length > 0) return missing;
        try { ProfileEdits.ValidateDraft(profile); return ""; }
        catch (ProfileEditException error) { return error.Message; }
    }
}

using Tarvis.Protocol;

namespace Tarvis.Core;

// Only bounded local codes reach the window/journal. Provider text, URLs and
// credentials never determine the action or become its explanation.
public static class VkConnectionIssue
{
    public static bool Known(string code) => code == "ANON_BLOCKED" || VkAccountPolicy.AccessCodes.Contains(code) ||
        VkAccountPolicy.AccountBlocks.Contains(code) || code is "SESSION_RENEW_REQUIRED" or "STORAGE_LOCKED" or
        "LIMITED" or "NETWORK_REQUIRED" or "NETWORK_BLOCKED" or "NETWORK_CHANGED" or "NETWORK_DNS" or "NETWORK" or "TIMEOUT" or
        "TLS" or "CALL_UNAVAILABLE" or "CALL_FULL" or "SDK_1107" or "SDK_104" or "SDK_10" or "VK_10" or "VK_7" or "VK_15" or "VK_1051" or
        "SESSION_RECOVERY_WAIT" or "SESSION_RETRY_WAIT";

    public static string Message(string code) => code == "ANON_BLOCKED"
        ? "ВК отклонил анонимное подключение. В блоке «Режим ВК» выберите «Без аккаунта» или «С аккаунтом». Существующие ВК-хеши сохранены."
        : VkAccountPolicy.Message(code);

    public static string FromSnapshot(ServiceSnapshot? value)
    {
        if (value?.VkTeams == true) return "";
        if (value?.State is not ("error" or "user_interaction_required") || value.PendingCaptchas > 0) return "";
        var failure = value.Logs.LastOrDefault(x => (x.Level is "error" or "warning") &&
            (x.Slot == null || x.Slot == value.Slot));
        if (failure?.Code.StartsWith("vk_account_", StringComparison.Ordinal) != true) return "";
        string code = failure.Code[11..];
        return Known(code) ? code : "";
    }
}

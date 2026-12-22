using System.Diagnostics;
using System.Text;

namespace Tarvis.Core;

public enum FailureArea { Interface, Runtime, Operation }

public static class FailureDiagnostics
{
    public static string Format(Exception error, FailureArea area, string? code = null, JournalOperation? operation = null, DateTimeOffset? at = null)
    {
        var report = new StringBuilder();
        report.AppendLine($"{at ?? DateTimeOffset.UtcNow:O} · {area} · TARVIS {typeof(FailureDiagnostics).Assembly.GetName().Version}");
        if (KnownCode(code)) report.AppendLine("Код: " + code);
        if (operation != null)
        {
            report.AppendLine("Действие: " + operation.Action);
            report.AppendLine("Раздел: " + operation.Section);
            if (operation.Slot is int slot) report.AppendLine("Профиль: " + (slot + 1));
            report.AppendLine("Уровень: " + operation.Level);
        }
        // Exception messages, Data, file paths and arguments can contain profile
        // credentials or activation URLs. Record metadata only, including inner
        // exceptions, without calling Exception.ToString().
        for (int depth = 0; depth < 4 && error != null; depth++, error = error.InnerException!)
        {
            report.AppendLine($"{error.GetType().FullName} · HRESULT 0x{error.HResult:X8}");
            foreach (var frame in new StackTrace(error, false).GetFrames().Take(24))
                if (frame.GetMethod() is { } method)
                    report.AppendLine($"  {method.DeclaringType?.FullName}.{method.Name}");
        }
        return report.ToString();
    }
    public static bool KnownCode(string? code) => RoutingDiagnostics.KnownLogCode(code) || TeamsDiagnostics.KnownLogCode(code) || (code?.StartsWith("vk_account_", StringComparison.Ordinal) == true && VkConnectionIssue.Known(code[11..])) || LocalOperationFailure.KnownCode(code) || ProfileEdits.FailureReason(code) != null || LocalServiceAccess.KnownCode(code) || VpnSharingPolicy.KnownCode(code) || code is "dns" or "timeout" or "authentication" or "main_password" or "host_key" or
        "connection_refused" or "network_unreachable" or "network_denied" or "authentication_timeout" or "connection_closed" or
        "command_timeout" or "command_connection" or "ssh_protocol" or "sudo" or "invalid_response" or "uncertain" or "server_action" or
        "cancelled" or "profile_conflict" or "profile_validation" or "service_request" or "invalid_document" or "application_error";
}

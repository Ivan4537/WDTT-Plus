using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class RoutingDiagnostics
{
    private static readonly string[] Reasons = ["not_found", "timeout", "dns_error", "address_limit", "empty_rules", "route_limit"];
    public static bool KnownLogCode(string? code) => code is "routing_domain" or "routing_plan" or "routing_no_ipv4" || SkippedCode(code) > 0 ||
        code != null && (Reasons.Any(reason => code == "routing_" + reason) ||
        code.StartsWith("routing_start_", StringComparison.Ordinal) && long.TryParse(code[14..], out long generation) && generation >= 0);

    private static bool Number(string text, int maximum, out int value)
    {
        value = 0;
        return Regex.IsMatch(text, @"\A(?:0|[1-9][0-9]{0,5})\z") && int.TryParse(text, out value) && value <= maximum;
    }

    public static RuntimeEvent? Parse(string line, StartRequest active)
    {
        if (active.Mode != "vpn") return null;
        if (line == "ROUTING_BEGIN_V1") return new("routing_begin", "Проверяем IPv4-адреса правил VPN.");
        var fields = line.Split('|');
        if (fields.Length == 6 && fields[0] == "ROUTING_PLAN_V1" &&
            Number(fields[1], 128, out int rules) && rules == active.Routing.Rules.Length &&
            Number(fields[2], rules, out int domains) && Number(fields[3], 8192, out int addresses) &&
            Number(fields[4], 262144, out int routes) && Number(fields[5], domains, out int skipped))
            return new("routing_plan", $"Правила VPN: проверено доменов — {domains}; получено IPv4-адресов — {addresses}; сформировано маршрутов — {routes}; пропущено правил — {skipped}.", Index: skipped, Value: "routing_plan");
        if (fields.Length != 4 || !Number(fields[3], 262144, out int count)) return null;
        string code = fields[1], domain = fields[2];
        bool configured = ConfiguredDomain(active, domain);
        if (fields[0] == "ROUTING_DOMAIN_V1" && configured)
        {
            if (code == "ok" && count is > 0 and <= 64)
                return new("routing_detail", $"Правила VPN: домен «{domain}» — получено IPv4-адресов: {count}.", Value: "routing_domain");
            if (code == "no_ipv4" && count == 0)
                return new("routing_detail", $"Правила VPN: у домена «{domain}» нет IPv4 A-записей. Это правило пропущено в текущем подключении.", "warning", Value: "routing_no_ipv4");
            // The final failure frame owns the error transition. Details for
            // other rules and the complete route count may arrive before it.
            if (Reasons.Contains(code) && code is not ("empty_rules" or "route_limit") &&
                (code == "address_limit" ? count > 64 : count == 0))
                return new("routing_detail", Failure(code, domain, count), "warning", Value: "routing_" + code);
        }
        if (fields[0] != "VPN_ROUTING_ERROR_V1" || !Reasons.Contains(code)) return null;
        if (code is "empty_rules" or "route_limit")
        {
            if (domain != "-" || code == "empty_rules" && count != 0 || code == "route_limit" && count <= 4096) return null;
        }
        else if (!configured || (code == "address_limit" ? count <= 64 : count != 0)) return null;
        return new("error", Failure(code, domain, count), "error", Value: "routing_" + code);
    }

    private static string Failure(string reason, string domain, int count) => reason switch {
        "not_found" => $"Правила VPN: домен «{domain}» не существует по ответу DNS. Исправьте или удалите это правило.",
        "timeout" => $"Правила VPN: истекло время ожидания DNS для домена «{domain}». Проверьте сеть и повторите подключение.",
        "address_limit" => $"Правила VPN: домен «{domain}» вернул {count} IPv4-адресов; допустимо не более 64. Уточните правило.",
        "empty_rules" => "VPN не подключён: после проверки доменов не осталось рабочих адресных правил. Исправьте список; переход на полный VPN не выполнялся.",
        "route_limit" => $"Правила VPN: сформировано маршрутов — {count}; допустимо не более 4096. Сократите список адресов или доменов.",
        _ => $"Правила VPN: не удалось получить корректный ответ DNS для домена «{domain}». Проверьте DNS и повторите подключение."
    };

    public static string PartialMessage(int count) => $"VPN подключён с неполным списком правил: пропущено доменов без IPv4 A-записей — {count}. Остальные правила применены. Домены указаны в журнале; сохранённый список не изменён.";

    // Exclude raw log text and domain names from this technical summary. The
    // connection report also includes the separately redacted journal.
    public static string Report(ServiceSnapshot state)
    {
        int skipped = SkippedCount(state);
        if (skipped > 0) return PartialMessage(skipped);
        string code = FailureCode(state);
        if (code.Length == 0) return "";
        string reason = code[8..] switch {
            "not_found" => "домен не существует по ответу DNS",
            "timeout" => "истекло время ожидания DNS",
            "address_limit" => "превышен предел 64 IPv4-адреса на домен",
            "empty_rules" => "не осталось рабочих адресных правил",
            "route_limit" => "превышен предел 4096 маршрутов",
            _ => "некорректный или неполный ответ DNS"
        };
        return $"Настройка правил VPN остановлена: {reason}. Код: {code}. Подробности расчёта правил — в журнале подключения.";
    }

    public static string FailureCode(ServiceSnapshot? state)
    {
        // After a terminal error the service clears its desired connection,
        // including Mode. The latest failure still belongs to the last slot.
        if (state?.State != "error") return "";
        string? code = state.Logs.LastOrDefault(entry => entry.Slot == state.Slot && entry.Level is "error" or "warning")?.Code;
        return code != null && Reasons.Any(reason => code == "routing_" + reason) ? code : "";
    }

    private static bool ConfiguredDomain(StartRequest active, string domain)
    {
        if (active.Routing.Mode == "all" || System.Net.IPAddress.TryParse(domain, out _)) return false;
        try { return RoutingRules.Normalize(domain) == domain && active.Routing.Rules.Contains(domain, StringComparer.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    private static int SkippedCode(string? code, long? generation = null)
    {
        if (code == null || !code.StartsWith("routing_skipped_", StringComparison.Ordinal)) return 0;
        var fields = code.Split('_');
        return fields.Length == 4 && long.TryParse(fields[2], out long value) && value >= 0 &&
            (generation == null || generation == value) && Number(fields[3], 128, out int count) && count > 0 ? count : 0;
    }

    public static int SkippedCount(ServiceSnapshot state)
    {
        if (state.Mode != "vpn" || state.State != "vpn_ready") return 0;
        return state.Logs.Where(entry => entry.Slot == state.Slot).Select(entry => SkippedCode(entry.Code, state.Generation)).LastOrDefault(count => count > 0);
    }
}

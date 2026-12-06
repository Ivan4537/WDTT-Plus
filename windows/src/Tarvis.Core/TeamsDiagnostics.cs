using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class TeamsDiagnostics
{
    private static readonly Dictionary<string, string> Stages = new() {
        ["guest"] = "получение гостевого доступа", ["session"] = "открытие гостевой сессии",
        ["token"] = "доступ к звонкам", ["login"] = "вход в сервис звонков", ["call"] = "подготовка звонка",
        ["turn"] = "получение реквизитов подключения", ["storage"] = "локальное хранилище",
        ["group"] = "подготовка потоков", ["request"] = "запрос к сервису"
    };
    public static bool Valid(TeamsIssue value) => value.Group is >= 0 and <= 15 && Stages.ContainsKey(value.Stage) &&
        (value.Code is "NETWORK" or "LIMIT" or "RETRY_REQUIRED" or "STORAGE" or "RESPONSE" || Regex.IsMatch(value.Code, @"\A(API_[0-9]{1,6}|HTTP_[1-5][0-9]{2})\z"));
    public static bool KnownLogCode(string? code) => code == "vk_teams_READY" || code?.StartsWith("vk_teams_", StringComparison.Ordinal) == true && Valid(new(0, "request", code[9..], false));
    public static TeamsIssue? Parse(string line)
    {
        var parts = line.Split('|');
        if (parts.Length is < 3 or > 4 || parts[0] is not ("TEAMS_ERROR" or "TEAMS_RETRY")) return null;
        int group = 0;
        if (parts.Length == 4 && !int.TryParse(parts[3], out group)) return null;
        var issue = new TeamsIssue(group, parts[2], parts[1], parts[0] == "TEAMS_RETRY");
        return Valid(issue) ? issue : null;
    }
    public static int? Ready(string line) => line.StartsWith("TEAMS_READY|", StringComparison.Ordinal) &&
        int.TryParse(line[12..], out int group) && group is >= 0 and <= 15 ? group : null;
    public static string Message(TeamsIssue value) => value.Retrying
        ? "Получение гостевого доступа пока не завершено. TARVIS подождёт и повторит запрос при доступной сети. Работающие каналы сохраняются. Можно отключиться или выбрать другой режим ВК."
        : value.Code == "RETRY_REQUIRED" || value.Stage is "guest" or "call" && (value.Code is "NETWORK" or "RESPONSE" || value.Code.StartsWith("HTTP_5", StringComparison.Ordinal))
        ? "Ответ ВК Teams на создание не получен. Подождите минуту и нажмите «Подключить» снова. Повторное создание не запускалось автоматически. Можно выбрать другой режим ВК."
        : value.Code switch {
            "NETWORK" => "Не удалось связаться с ВК Teams. Проверьте сеть и повторите подключение. Сохранённые данные не удалены.",
            "LIMIT" or "HTTP_429" => "Запросы временно ограничены. Подождите несколько минут и повторите подключение. Можно выбрать другой режим ВК.",
            "STORAGE" => "Не удалось открыть сохранённый гостевой доступ. В параметрах режима ВК нажмите «Обновить гостевой доступ» и подключитесь снова. Остальные данные профиля сохранятся.",
            _ => "ВК Teams не предоставил гостевой доступ. Повторите подключение позже или выберите другой режим ВК. Данные профиля сохранены."
        };
    public static string Log(TeamsIssue issue) => $"ВК Teams: {Stages[issue.Stage]}; код {issue.Code}; группа {issue.Group + 1}; {(issue.Retrying ? "ожидание повтора" : "нужно действие")}. {Message(issue)}";
    public static TeamsIssue? Current(ServiceSnapshot? state) => state?.VkTeams == true && state.State is not ("disconnected" or "hash_check_complete")
        ? state.TeamsIssues?.LastOrDefault(Valid) : null;
}

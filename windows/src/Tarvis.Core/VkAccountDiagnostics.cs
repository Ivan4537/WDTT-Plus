using Tarvis.Protocol;

namespace Tarvis.Core;

public static class VkAccountDiagnostics
{
    public static string Mode(bool authorized, bool teams = false) => teams ? "Без аккаунта" : authorized ? "С аккаунтом" : "Анонимно";

    public static string StartSummary(bool authorized, bool fastCalls, bool checkingHashes, bool teams = false) =>
        $"Режим ВК: {Mode(authorized, teams)}; действие: {(checkingHashes ? "проверка хешей" : "подключение")}; " +
        (teams ? "ВК Teams; ВК-хеши не используются; " : "") +
        $"быстрые звонки: {(authorized || teams ? "не используются" : fastCalls ? "включены настройкой" : "выключены настройкой")}.";

    public static IReadOnlyList<DiagnosticFact> OperationFacts(ServiceSnapshot? state) =>
        state?.Slot is >= 0 and <= 2
            ? [new("Последняя операция транспорта", "Профиль", (state.Slot.GetValueOrDefault() + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
               new("Последняя операция транспорта", "Режим ВК при запуске", Mode(state.VkAuthorized, state.VkTeams))]
            : [];

    public static IReadOnlyList<DiagnosticFact> Facts(Profile profile, VkAccountView? view)
    {
        string Code(string value) => value.Length == 0 ? "нет" : VkConnectionIssue.Known(value) || value is "PAUSED" or "CHECK_COOLDOWN" or "CREATE_UNKNOWN" or "CREATE_BLOCKED" or "CREATE_BUDGET" or "VK_RESPONSE" ? value : "другой код";
        var facts = new List<DiagnosticFact> {
            new("Звонки ВК", "Выбранный режим", Mode(profile.VkAuthorized, profile.VkTeams)),
            new("Звонки ВК", "Локальная привязка аккаунта", profile.VkAccountId.Length > 0 ? "есть" : "нет")
        };
        if (profile.VkTeams)
        {
            facts.Add(new("Звонки ВК", "Источник подключения", "ВК Teams; гостевая сессия; вход и ВК-хеши не используются"));
            return facts;
        }
        if (view == null) { facts.Add(new("Звонки ВК", "Состояние входа", "в этом запуске не загружалось; запросы к ВК не выполнялись")); return facts; }
        facts.Add(new("Звонки ВК", "Вход в загруженной сессии", view.Uid > 0 ? "сохранён" : "нет"));
        facts.Add(new("Звонки ВК", "Последний код аккаунта", Code(view.Status)));
        facts.Add(new("Звонки ВК", "Доступ для новых действий, последнее состояние", Code(view.AccessIssue)));
        facts.Add(new("Звонки ВК", "Повтор после потерянного ответа ожидает разрешения", view.RenewalPending ? "да" : "нет"));
        facts.Add(new("Звонки ВК", "Сессий ожидают автоматического восстановления", view.RecoveryWaiting.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        facts.Add(new("Звонки ВК", "Автоматическое восстановление выполнялось", view.SessionRecoveredAt > 0 ? "да" : "нет"));
        facts.Add(new("Звонки ВК", "Неизвестен результат создания", view.CreationBlocked ? "да" : "нет"));
        facts.Add(new("Звонки ВК", "Получено хешей до применения", view.Hashes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return facts;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record SavedFailureHistory(IReadOnlyList<LogEntry> Operations, string Technical)
{
    public static SavedFailureHistory Read(string source)
    {
        string safe = SupportDiagnostics.SafeFailureLog(source);
        var operations = new List<LogEntry>(); var technical = new List<string>();
        foreach (string block in Regex.Split(safe, @"(?=^[0-9TZ:.+\-]+ · (?:Interface|Runtime|Operation) · TARVIS )", RegexOptions.Multiline))
        {
            if (string.IsNullOrWhiteSpace(block)) continue;
            string[] lines = block.Split('\n');
            bool operation = lines[0].Contains(" · Operation · ", StringComparison.Ordinal);
            string code = lines.FirstOrDefault(x => x.StartsWith("Код: ", StringComparison.Ordinal))?[5..] ?? "";
            string? message = operation ? Message(code) : null;
            string timestamp = lines[0].Split(" · ")[0];
            if (message == null || !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            { technical.Add(block.Trim()); continue; }
            string action = lines.FirstOrDefault(x => x.StartsWith("Действие: ", StringComparison.Ordinal))?["Действие: ".Length..] ?? "";
            string section = lines.FirstOrDefault(x => x.StartsWith("Раздел: ", StringComparison.Ordinal))?[8..] ?? "";
            string level = lines.FirstOrDefault(x => x.StartsWith("Уровень: ", StringComparison.Ordinal))?[9..] ?? "warning";
            int? slot = lines.FirstOrDefault(x => x.StartsWith("Профиль: ", StringComparison.Ordinal)) switch
            { "Профиль: 1" => 0, "Профиль: 2" => 1, "Профиль: 3" => 2, _ => null };
            bool contextual = JournalOperation.KnownAction(action) && JournalOperation.KnownSection(section);
            if (contextual) message = new JournalOperation(action, section, slot, level).Describe(message);
            else
            {
                // Old metadata has neither action nor profile. Do not infer them
                // from the currently selected profile or a stack trace.
                slot = null; level = "warning";
                message = "Прежняя запись без названия действия: " + message;
            }
            // The timestamp is stable when a log grows or rotates. An ordinal
            // would replace unrelated historical entries on the next refresh.
            operations.Add(new(at.UtcTicks, level, message, 1, slot, at.ToUnixTimeMilliseconds()) { Code = code });
            if (code is "application_error" or "invalid_response" or "uncertain") technical.Add(block.Trim());
        }
        return new(operations, string.Join("\n\n", technical));
    }
    private static string? Message(string code) => ProfileEdits.FailureReason(code) ?? (LocalOperationFailure.KnownCode(code) ? LocalOperationFailure.Message(code) : MessageForCode(code));
    private static string? MessageForCode(string code) => VpnSharingPolicy.KnownCode(code) ? VpnSharingPolicy.Message(code) :
        LocalServiceAccess.KnownCode(code) ? LocalServiceAccess.Message(code) : code switch
    {
        "cancelled" => "Запрос отменён.",
        "application_error" => "Операция не выполнена. Технические сведения сохранены в журнале приложения.",
        "server_action" => "Сервер не подтвердил выполнение операции. Подробности доступны в диагностике сервера.",
        "invalid_response" => "Не удалось проверить ответ сервера. Результат операции не подтверждён.",
        "uncertain" => "Связь с сервером прервалась. Результат операции не подтверждён; проверьте состояние сервера перед повторением.",
        "network_denied" => "Windows запретила сетевое соединение. Проверьте правила доступа к сети.",
        "authentication_timeout" => "Вход по SSH не завершился за отведённое время.",
        "connection_closed" => "SSH-соединение закрылось до завершения запроса.",
        "command_timeout" => "Не удалось дождаться завершения команды на сервере.",
        "command_connection" => "SSH-соединение прервалось при выполнении команды на сервере. Проверьте результат перед повторением.",
        "ssh_protocol" => "Не удалось согласовать SSH-соединение с сервером.",
        "main_password" => "TARVIS отклонил главный пароль сервера. Проверьте его в настройках SSH-доступа.",
        "profile_validation" => "Параметры профиля не прошли проверку. Проверьте настройки профиля.",
        "profile_conflict" => "Настройки изменились в другом окне. Загрузите сохранённые настройки и повторите действие.",
        "authentication" => "Сервер отклонил вход по SSH. Проверьте SSH-пароль или ключ.",
        "host_key" => "Ключ SSH-сервера не совпал с сохранённым. Проверьте подлинность сервера.",
        "sudo" => "Недостаточно прав Linux для управления сервером. Проверьте root или sudo.",
        "dns" => "Не удалось определить адрес сервера через DNS.",
        "timeout" => "Сервер не ответил за отведённое время.",
        "connection_refused" => "Сервер отклонил соединение. Проверьте адрес, порт и службу.",
        "network_unreachable" => "Сеть сервера недоступна.",
        "service_request" => "Не удалось выполнить запрос к сервису. Повторите попытку позже.",
        "invalid_document" => "Не удалось открыть файл или ссылку. Проверьте данные и пароль файла.",
        _ => null
    };
}

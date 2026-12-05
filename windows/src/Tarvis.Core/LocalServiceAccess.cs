namespace Tarvis.Core;

// These failures occur before a request (and its credentials) reaches the pipe.
public sealed class LocalServiceAccessException(string code) : IOException(LocalServiceAccess.Message(code))
{
    public string Code { get; } = code;
}

public static class LocalServiceAccess
{
    public static bool KnownCode(string? code) => code is "service_other_user" or "service_access_denied" or "service_untrusted";
    public static string Title(string? code) => code switch
    {
        "service_other_user" => "Служба для другой учётной записи",
        "service_access_denied" => "Нет доступа к службе",
        "service_untrusted" => "Служба не прошла проверку",
        _ => "Служба недоступна"
    };
    public static string Message(string? code) => code switch
    {
        "service_other_user" => "Эта установка TARVIS разрешает доступ только пользователю, выбранному при установке. Обновите приложение установщиком с подтверждением администратора, чтобы подключаться из других учётных записей Windows.",
        "service_access_denied" => "Windows отказала в доступе к службе TARVIS. Проверьте права учётной записи; если приложение установлено для неё, восстановите его установщиком.",
        "service_untrusted" => "Не удалось подтвердить подлинность локальной службы TARVIS. Восстановите приложение установщиком.",
        _ => "Служба подключения недоступна. Проверьте её состояние или восстановите приложение установщиком."
    };
}

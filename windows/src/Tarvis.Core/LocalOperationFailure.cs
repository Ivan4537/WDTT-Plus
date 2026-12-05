namespace Tarvis.Core;

public static class LocalOperationFailure
{
    // Do not expose paths or exception messages. Apply file-specific advice only
    // to IO exceptions, never to a COM/SSH/network error with a coinciding code.
    public static string Code(Exception error) => error switch
    {
        UnauthorizedAccessException => "file_access_denied",
        FileNotFoundException or DirectoryNotFoundException => "file_missing",
        PathTooLongException => "path_too_long",
        IOException e when e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) => "disk_full",
        IOException e when e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) => "file_busy",
        _ => "application_error"
    };
    public static bool KnownCode(string? code) => code is "file_access_denied" or "file_missing" or "path_too_long" or "disk_full" or "file_busy";
    public static string Message(Exception error) => Message(Code(error));
    public static string Message(string code) => code switch
    {
        "file_access_denied" => "Windows отказала в доступе при выполнении действия. Проверьте разрешения; подробности доступны в журнале приложения.",
        "file_missing" => "Файл или папка больше не найдены. Выберите их заново и повторите действие.",
        "path_too_long" => "Путь к файлу слишком длинный. Выберите папку с более коротким путём.",
        "disk_full" => "На диске недостаточно свободного места. Освободите место и повторите действие.",
        "file_busy" => "Файл занят другой операцией или программой. Дождитесь её завершения и повторите действие.",
        _ => "Операция не выполнена. Подробности ошибки доступны в журнале приложения."
    };
}

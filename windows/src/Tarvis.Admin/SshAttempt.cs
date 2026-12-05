namespace Tarvis.Admin;

// Only locally selected stages/codes and numbers. No endpoints or peer output.
public sealed record SshAttempt(string Stage, long Milliseconds, string Code)
{
    public string Summary => "SSH · " + (Stage switch
    {
        "connect" => "подключение", "ssh_banner" => "согласование SSH", "host_key" => "вход в Linux",
        "command" => "ответ управления сервером", _ => "запрос"
    }) + $" · {Milliseconds / 1000d:F1} с · " + (Code == "reply_received" ? "ответ получен" : new AdminException(Code).Message);
}

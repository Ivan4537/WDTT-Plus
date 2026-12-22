using System.Text.RegularExpressions;
using Tarvis.Protocol;

namespace Tarvis.Core;

// Stored only inside the CurrentUser vault. Never part of StartRequest or exports.
public sealed class ServerAccess
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "root";
    public string HostKey { get; set; } = "";
    public string Password { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string Passphrase { get; set; } = "";
    public string MainPassword { get; set; } = "";
    public string BotAdminId { get; set; } = "";
    public string BotToken { get; set; } = "";
    public bool Sudo { get; set; }

    public void Validate()
    {
        ValidateCredentials();
        if (!Regex.IsMatch(HostKey, "\\ASHA256:[A-Za-z0-9+/]{43}\\z"))
            throw new ProfileEditException("Сначала подтвердите ключ SSH-сервера в настройке доступа.", "server_access");
    }

    // The setup form can validate credentials before discovering a host key.
    // Saving configured access and every authenticated transport still call Validate.
    public void ValidateCredentials()
    {
        // Cached bot values are not SSH credentials. An old/partial cache must
        // not block access to the server or its explicit bot-disable action.
        if (!ConnectionLink.ValidHost(Host) || Port is < 1 or > 65535 ||
            !Regex.IsMatch(User, "\\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\\z") ||
            MainPassword.Length is < 1 or > 1024 || MainPassword.Any(char.IsControl) ||
            BotAdminId.Length > 64 || BotToken.Length > 256 ||
            Password.Length > 4096 || Passphrase.Length > 4096 || PrivateKey.Length > 32768 ||
            (PrivateKey.Length == 0 ? Password.Length == 0 || Passphrase.Length != 0 : Password.Length != 0))
            throw new ProfileEditException("Проверьте SSH-адрес, порт, пользователя и главный пароль. Выберите один способ входа: пароль или закрытый ключ.");
        if (PrivateKey.Length > 0 && (!PrivateKey.Contains("PRIVATE KEY-----", StringComparison.Ordinal) || PrivateKey.Contains('\0')))
            throw new ProfileEditException("Закрытый SSH-ключ не распознан.");
    }
    public override string ToString() => "ServerAccess [protected]";
}

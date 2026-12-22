using System.Globalization;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

// Optional self-hosted management bot, unrelated to remote profile services.
public sealed class ServerBotSettings(string adminId = "", string token = "", bool disable = false)
{
    public string AdminId { get; } = adminId.Trim();
    public string Token { get; } = token.Trim();
    // One confirmed deployment only. Never persisted as a profile preference.
    public bool Disable { get; } = disable;
    public bool HasValues => AdminId.Length != 0 || Token.Length != 0;

    public void Validate()
    {
        if (Disable && HasValues) throw new ProfileEditException("Выберите одно действие: настроить бота или отключить его.");
        if (!HasValues) return; // Empty means keep the server's current values.
        if (!Regex.IsMatch(AdminId, @"\A[0-9]{1,19}\z") ||
            !long.TryParse(AdminId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0 ||
            Token.Length > 256 || !Regex.IsMatch(Token, @"\A[0-9]+:[A-Za-z0-9_-]+\z"))
            throw new ProfileEditException("Для настройки бота заполните оба поля: числовой Telegram ID владельца и токен от BotFather. Чтобы сохранить настройки сервера, оставьте оба поля пустыми.");
    }
    public override string ToString() => "ServerBotSettings [protected]";
}

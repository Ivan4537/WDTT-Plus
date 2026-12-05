using System.Text;

namespace Tarvis.Core;

// Standard WIFI payload. Never include credentials or this payload in logs.
public static class WifiQr
{
    public static string Content(string name, string password)
    {
        if (Encoding.UTF8.GetByteCount(name) is < 1 or > 32 || password.Length is < 8 or > 63 ||
            name.Any(char.IsControl) || password.Any(char.IsControl))
            throw new ProfileEditException("Windows не предоставила подходящие данные Wi-Fi для QR-кода. Используйте имя и пароль сети.");
        return "WIFI:T:WPA;S:" + Escape(name) + ";P:" + Escape(password) + ";;";
    }
    private static string Escape(string value)
    {
        var result = new StringBuilder();
        foreach (char c in value)
        {
            if (c is '\\' or ';' or ',' or '"' or ':') result.Append('\\');
            result.Append(c);
        }
        return result.ToString();
    }
}

using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Tarvis.Core;

// Classify typed evidence only. Exception messages can contain URLs, credentials
// or untrusted remote text and must never select or become the explanation.
public static class NetworkFailure
{
    public static string Code(Exception error)
    {
        for (Exception? current = error, next; current != null; current = next)
        {
            next = current.InnerException;
            if (current is HttpRequestException http)
            {
                if (http.HttpRequestError == HttpRequestError.NameResolutionError) return "dns_failed";
                if (http.HttpRequestError == HttpRequestError.SecureConnectionError) return "tls_failed";
                if (http.HttpRequestError == HttpRequestError.ProxyTunnelError) return "proxy_tunnel_failed";
            }
            if (current is AuthenticationException) return "tls_failed";
            if (current is SocketException socket)
            {
                string? code = socket.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "dns_failed",
                    SocketError.ConnectionRefused => "connection_refused",
                    SocketError.NetworkDown or SocketError.NetworkUnreachable or SocketError.HostUnreachable => "network_unreachable",
                    SocketError.ConnectionReset or SocketError.ConnectionAborted => "connection_closed",
                    SocketError.AccessDenied => "network_access_denied",
                    SocketError.TimedOut => "timeout", _ => null
                };
                if (code != null) return code;
            }
            if (current is TimeoutException) return "timeout";
        }
        return "connection_failed";
    }

    public static string? Detail(string? code) => code switch
    {
        "dns_failed" => "Не удалось определить адрес сервера через DNS.",
        "tls_failed" => "Не удалось установить защищённое соединение с сервером (TLS).",
        "proxy_tunnel_failed" => "Прокси не подтвердил создание туннеля к сайту.",
        "connection_refused" => "Соединение отклонено на сетевом уровне.",
        "network_unreachable" => "Сеть или адрес назначения недоступны по текущему маршруту.",
        "connection_closed" => "Соединение прервалось до завершения запроса.",
        "network_access_denied" => "Windows не разрешила сетевое соединение. Проверьте правила брандмауэра и сетевые политики.",
        "timeout" => "Время ожидания ответа истекло.",
        _ => null
    };

    public static string RemoteMessage(bool authoritative, int? status, int? retry, string? code)
    {
        if (authoritative) return "Сервис отклонил использование профиля. Обновите доступ или откройте выданное действие.";
        return status switch
        {
            429 when retry is > 0 and <= 86400 => "Сервис ограничил частоту запросов. Повторите через " +
                (retry >= 60 ? $"{(retry.Value + 59) / 60} мин." : $"{retry} сек."),
            429 => "Сервис ограничил частоту запросов. Подождите немного и повторите попытку.",
            408 or 504 => "Сервис не завершил запрос вовремя. Повторите попытку позже.",
            >= 500 and <= 599 => "Сервис вернул ошибку. Повторите попытку позже; проверка доступа не завершена.",
            >= 300 and <= 399 => "Сервис предложил перенаправление, которое приложение не использует. Запрос не завершён.",
            _ when code == "invalid_response" => "Ответ сервиса не прошёл проверку. Повторите запрос позже или обновите приложение.",
            _ when Detail(code) is { } detail => "Не удалось выполнить запрос к сервису. " + detail,
            _ => "Не удалось выполнить запрос к сервису. Повторите попытку."
        };
    }
}

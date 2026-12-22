using System.Diagnostics;

namespace Tarvis.Core;

public sealed record TeamsServiceProbe(string Host, string State, int? HttpStatus = null, long Milliseconds = 0);
public static class TeamsServiceDiagnostics
{
    // HEAD / only. No account, session, token, call or credential endpoint.
    public static async Task<IReadOnlyList<TeamsServiceProbe>> CollectAsync(Func<string, CancellationToken, Task<int>> head, CancellationToken token = default)
    {
        return await Task.WhenAll(new[] { "u.myteam.vmailru.net", "calls.okcdn.ru" }.Select(async host =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                int status = await head(host, token);
                return new TeamsServiceProbe(host, status is >= 100 and <= 599 ? "http_response" : "error", status is >= 100 and <= 599 ? status : null, watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(host, "timeout", Milliseconds: watch.ElapsedMilliseconds); }
            catch (VkAccountException e) { return new(host, e.Code switch { "NETWORK_CHANGED" => "network_changed", "NETWORK_REQUIRED" => "network_unavailable", "NETWORK_BLOCKED" => "network_blocked", "TLS" => "tls", "TIMEOUT" => "timeout", _ => "network" }, Milliseconds: watch.ElapsedMilliseconds); }
            catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException)
            { return new(host, "network", Milliseconds: watch.ElapsedMilliseconds); }
        }));
    }
    public static string Describe(TeamsServiceProbe value) => (value.State switch
    {
        "http_response" => $"HTTPS ответил: HTTP {value.HttpStatus}",
        "timeout" => "Ответ не получен вовремя", "network_changed" => "Во время проверки изменилась сеть",
        "network_unavailable" => "Не выбрано подключение к провайдеру; причины см. в разделе выбора исходной сети", "network_blocked" => "Windows отклонила прямое соединение",
        "tls" => "Не удалось установить защищённое соединение", _ => "Не удалось связаться с узлом"
    }) + $"; {Math.Clamp(value.Milliseconds, 0, 10000)} мс";
}

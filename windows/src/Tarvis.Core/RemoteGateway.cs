using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class RemoteRequestException(bool authoritative, RemoteFailurePresentation? presentation = null, int? httpStatus = null, int? retryAfterSeconds = null, bool transportFailure = false, string? failureCode = null)
    : Exception(NetworkFailure.RemoteMessage(authoritative, httpStatus, retryAfterSeconds, failureCode))
{
    public bool Authoritative { get; } = authoritative;
    public bool TemporarilyUnavailable => !Authoritative && (HttpStatus is null or 408 or 429 or >= 500 and <= 599 ||
        transportFailure && HttpStatus is >= 200 and <= 299);
    public RemoteFailurePresentation? Presentation { get; } = presentation;
    public int? HttpStatus { get; } = httpStatus;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}

public interface IRemoteGateway
{
    Task<RemoteDelivery> ReceiveAsync(string link, Guid device, IReadOnlyCollection<string> bindings, CancellationToken token);
    Task<RemoteAccessStatus> StatusAsync(Profile profile, Guid device, CancellationToken token);
    Task<RemoteLaunch> BeginAsync(Profile profile, Guid device, bool continuation, CancellationToken token);
    Task<(string State, string Document)> CompleteAsync(RemoteLaunch launch, Guid device, CancellationToken token);
    Task<RemoteProfileExchange> SubmitAsync(Profile profile, Guid device, IReadOnlyList<string> values, CancellationToken token) => throw new NotSupportedException();
    Task<string> InvokeAsync(Profile profile, Guid device, CancellationToken token) => throw new NotSupportedException();
}

// User frontend only. Neither the service nor transport RPC receives capabilities.
public sealed class RemoteGateway : IRemoteGateway, IDisposable
{
    private readonly HttpClient client;
    private readonly TimeSpan timeout;
    public RemoteGateway() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { }
    public RemoteGateway(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        this.timeout = timeout ?? TimeSpan.FromSeconds(12);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromSeconds(12)) throw new ArgumentOutOfRangeException(nameof(timeout));
        client = new(handler) { Timeout = this.timeout, MaxResponseContentBufferSize = RemoteDocuments.MaxResponseBytes };
    }
    public async Task<RemoteDelivery> ReceiveAsync(string link, Guid device, IReadOnlyCollection<string> bindings, CancellationToken token)
    {
        if (bindings.Count > 6 || bindings.Any(x => !RemoteDocuments.Opaque(x))) throw new ArgumentException();
        return await ReadReplyAsync(PostAsync(RemoteDocuments.DocumentLink(link), new {
            device = Device(device), label = "Windows", client = RuntimeContract.Version, system = Environment.OSVersion.Version.ToString(),
            timezone = TimeZoneInfo.Local.Id, bindings, platform = "windows"
        }, token), RemoteDocuments.Parse);
    }
    public async Task<IReadOnlyList<RemoteOptionalAction>> CatalogAsync(CancellationToken token = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(timeout);
        token = deadline.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{RemoteDocuments.TrustedHost}/api/client/actions?platform=windows");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > RemoteDocuments.MaxResponseBytes) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream(); byte[] buffer = new byte[4096];
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer, token)) > 0)
            {
                if (output.Length + count > RemoteDocuments.MaxResponseBytes) throw new InvalidDataException();
                output.Write(buffer, 0, count);
            }
            return RemoteDocuments.ParseCatalog(new UTF8Encoding(false, true).GetString(output.GetBuffer(), 0, (int)output.Length));
        }
        finally { CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(output.GetBuffer()); }
    }
    public async Task<RemoteAccessStatus> StatusAsync(Profile profile, Guid device, CancellationToken token) =>
        await ReadReplyAsync(AccessAsync(profile, device, "status", token), RemoteDocuments.ParseStatus);
    public async Task<RemoteLaunch> ExecuteFormAsync(RemoteActionForm form, Guid requestId, string value, CancellationToken token = default)
    {
        if (requestId == Guid.Empty || !RemoteActionForm.ValidToken(form.Token) || !RemoteDocuments.ServiceUrl(form.SubmitUrl) || !form.ValidValue(value))
            throw new ProfileEditException(form.InvalidText);
        try
        {
            return RemoteDocuments.ParseActionResult(await PostAsync(new Uri(form.SubmitUrl), new {
                token = form.Token, request_id = requestId.ToString("D"), value, client = RuntimeContract.Version, system = Environment.OSVersion.Version.ToString()
            }, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (RemoteRequestException error)
        {
            throw new ProfileEditException(error.HttpStatus switch {
                401 or 403 => "Действие устарело. Закройте это окно и откройте его заново, чтобы обновить данные.",
                409 => "Результат предыдущего запроса ещё уточняется. Подождите и повторите тот же вариант.",
                422 => form.InvalidText,
                429 when error.RetryAfterSeconds is > 0 => "Слишком много запросов. Повторите через " +
                    (error.RetryAfterSeconds >= 60 ? $"{(error.RetryAfterSeconds.Value + 59) / 60} мин." : $"{error.RetryAfterSeconds} сек."),
                429 => "Слишком много запросов. Подождите немного и повторите попытку.",
                _ => form.FailureMessage
            });
        }
        catch { throw new ProfileEditException(form.FailureMessage); }
    }
    public async Task<RemoteLaunch> BeginAsync(Profile profile, Guid device, bool continuation, CancellationToken token)
    {
        if (!continuation) return await ReadReplyAsync(AccessAsync(profile, device, "continue", token), RemoteDocuments.ParseLaunch);
        if (!RemoteProfileRules.CanContinue(profile.ContinuationKey, profile.ContinuationUrl, true, profile.ContinuationExpires, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new ProfileEditException("Продолжение недоступно или срок его действия истёк. Получите свежую ссылку.");
        return await ReadReplyAsync(PostAsync(new Uri(profile.ContinuationUrl), new {
            key = profile.ContinuationKey, device = Device(device), return_transport = "", platform = "windows"
        }, token), RemoteDocuments.ParseLaunch);
    }
    public async Task<(string State, string Document)> CompleteAsync(RemoteLaunch launch, Guid device, CancellationToken token)
    {
        if (!RemoteDocuments.Opaque(launch.CompletionKey) || !RemoteDocuments.ServiceUrl(launch.CompletionUrl) || launch.CompletionExpires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            throw new ProfileEditException("Срок получения результата истёк. Обновите состояние профиля.");
        return await ReadReplyAsync(PostAsync(new Uri(launch.CompletionUrl), new { key = launch.CompletionKey, device = Device(device) }, token), RemoteDocuments.ParseCompletion);
    }
    public async Task<RemoteProfileExchange> SubmitAsync(Profile profile, Guid device, IReadOnlyList<string> values, CancellationToken token)
    {
        if (!profile.Exchange.SubmitAvailable || !RemoteDocuments.Opaque(profile.Exchange.SubmitToken) || values.Count > 4 ||
            values.Any(x => !VkHashes.ValidInput(x) || VkHashes.Normalize(x) != x) || values.Distinct().Count() != values.Count) throw new ProfileEditException("Сервис не разрешил передачу этого набора значений.");
        return await ReadReplyAsync(AccessAsync(profile, device, "", token, profile.Exchange.SubmitToken, values, 0), RemoteDocuments.ParseExchangeResult);
    }
    public async Task<string> InvokeAsync(Profile profile, Guid device, CancellationToken token)
    {
        if (!profile.Exchange.ActionAvailable || !RemoteDocuments.Opaque(profile.Exchange.ActionToken)) throw new ProfileEditException("Сервис не предлагает действие обмена для этого профиля.");
        return await ReadReplyAsync(AccessAsync(profile, device, "", token, profile.Exchange.ActionToken), RemoteDocuments.ParseActionDocument);
    }
    private Task<string> AccessAsync(Profile profile, Guid device, string operation, CancellationToken token, string action = "", IReadOnlyList<string>? values = null, long? revision = null)
    {
        if (!RemoteDocuments.Opaque(profile.CapabilityKey) || !RemoteDocuments.ServiceUrl(profile.CapabilityUrl)) throw new ProfileEditException("В профиле нет корректного разрешения доступа. Получите свежую ссылку.");
        var payload = new Dictionary<string, object> { ["key"] = profile.CapabilityKey, ["device"] = Device(device), ["client"] = RuntimeContract.Version, ["platform"] = "windows",
            ["system"] = Environment.OSVersion.Version.ToString(), ["timezone"] = TimeZoneInfo.Local.Id, ["profile_revision"] = revision ?? profile.Revision,
            ["values"] = values ?? Array.Empty<string>() };
        if (operation.Length > 0) payload["operation"] = operation;
        if (action.Length > 0) payload["action"] = action;
        return PostAsync(new Uri(profile.CapabilityUrl), payload, token);
    }
    private static async Task<T> ReadReplyAsync<T>(Task<string> request, Func<string, T> parse)
    {
        string body = await request;
        try { return parse(body); }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException or ArgumentException)
        { throw new RemoteRequestException(false, httpStatus: 200, failureCode: "invalid_response"); }
    }
    private static string Device(Guid device) => device != Guid.Empty ? device.ToString("D") : throw new ArgumentException();
    private async Task<string> PostAsync(Uri url, object payload, CancellationToken token)
    {
        if (!RemoteDocuments.TrustedOrigin(url)) throw new ArgumentException();
        bool rejected = false; int? httpStatus = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(timeout);
        var requestToken = deadline.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
            httpStatus = (int)response.StatusCode;
            rejected = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone;
            if (response.Content.Headers.ContentLength > RemoteDocuments.MaxResponseBytes) throw new InvalidDataException();
            await using var input = await response.Content.ReadAsStreamAsync(requestToken);
            using var output = new MemoryStream(); byte[] buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await input.ReadAsync(buffer, requestToken)) > 0)
                {
                    if (output.Length + count > RemoteDocuments.MaxResponseBytes) throw new InvalidDataException();
                    output.Write(buffer, 0, count);
                }
                string body = new UTF8Encoding(false, true).GetString(output.GetBuffer(), 0, (int)output.Length);
                if (!response.IsSuccessStatusCode)
                {
                    RemoteFailurePresentation? presentation = null;
                    try { presentation = RemoteDocuments.ParseFailure(body); } catch { }
                    throw new RemoteRequestException(rejected, presentation, (int)response.StatusCode, RetryDelay(response));
                }
                return body;
            }
            finally { CryptographicOperations.ZeroMemory(buffer); CryptographicOperations.ZeroMemory(output.GetBuffer()); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (RemoteRequestException) { throw; }
        catch (Exception error) when (error is not InvalidDataException && (error is HttpRequestException or IOException or OperationCanceledException))
        { throw new RemoteRequestException(rejected, httpStatus: httpStatus, transportFailure: true,
            failureCode: error is OperationCanceledException ? "timeout" : NetworkFailure.Code(error)); }
        catch { throw new RemoteRequestException(rejected, httpStatus: httpStatus, failureCode: "invalid_response"); }
    }
    private static int? RetryDelay(HttpResponseMessage response)
    {
        try
        {
            var header = response.Headers.RetryAfter;
            double seconds = header?.Delta?.TotalSeconds ??
                (header?.Date - DateTimeOffset.UtcNow)?.TotalSeconds ?? 0;
            return seconds is > 0 and <= 86400 ? (int)Math.Ceiling(seconds) : null;
        }
        catch (FormatException) { return null; }
    }
    public void Dispose() => client.Dispose();
}

public static class RemoteProfileRules
{
    public static IReadOnlyList<string> LaunchTargets(RemoteLaunch launch, bool fallbackFirst = false)
    {
        if (!RemoteDocuments.ExternalUrl(launch.Url) || launch.Fallback.Length > 0 && !RemoteDocuments.ExternalUrl(launch.Fallback))
            throw new FormatException("Unsafe launch target");
        // Exact server-provided strings preserve nested query/fragment values.
        var targets = fallbackFirst ? new[] { launch.Fallback, launch.Url } : new[] { launch.Url, launch.Fallback };
        return targets.Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    }
    public static void ValidateUpdate(Profile current, RemoteDelivery update, string expectedBinding, long expectedRevision)
    {
        if (!current.Managed || current.Binding != expectedBinding || current.Revision != expectedRevision ||
            update.Kind != "update" || update.Binding != current.Binding || update.Connection == null ||
            update.Revision > 0 && update.Revision < current.Revision) throw new ProfileEditException("Профиль изменился или обновление относится к другой привязке. Перезагрузите профили.");
    }
    public static bool CanExport(Profile profile) => !profile.Managed;
    public static bool CanStart(bool hasCapability, bool? allowConnect, long currentRevision, long? pendingRevision) =>
        !hasCapability || allowConnect == true && !(pendingRevision > currentRevision);
    public static bool CanContinue(string key, string url, bool? available, long expires, long now) =>
        RemoteDocuments.Opaque(key) && RemoteDocuments.ServiceUrl(url) && available != false && (expires == 0 || expires > now);
}

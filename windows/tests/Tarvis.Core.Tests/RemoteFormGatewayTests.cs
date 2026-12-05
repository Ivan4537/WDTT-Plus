using System.Net;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RemoteFormGatewayTests
{
    private sealed class Handler(HttpStatusCode status, string body, string? retryAfter = null) : HttpMessageHandler
    {
        internal int Calls; internal string Payload = ""; internal Uri? Target;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Target=request.RequestUri; Payload=await request.Content!.ReadAsStringAsync(token);
            var response = new HttpResponseMessage(status) { Content=new StringContent(body) };
            if (retryAfter != null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return response;
        }
    }
    private static RemoteActionForm Form(string url="https://wdttplus.ru/opaque/execute") => new("opaque.segment-A."+new string('x',32),url,"Форма","Описание",[],"Значение","ед.","7",2,20,2,"От 2 до 20","Неверный ввод","Выполнить {value}","Ожидание","Сервис недоступен","Другой способ");
    [Fact]
    public async Task Exact_target_and_same_request_id_survive_an_explicit_repeat()
    {
        var handler=new Handler(HttpStatusCode.OK,"{\"version\":1,\"url\":\"https://example.org/exact?opaque=a%2Fb\"}");
        using var gateway=new RemoteGateway(handler);var id=Guid.NewGuid();
        var launch=await gateway.ExecuteFormAsync(Form(),id,"7"); Assert.Equal("https://example.org/exact?opaque=a%2Fb",launch.Url);
        string first=handler.Payload;await gateway.ExecuteFormAsync(Form(),id,"7");Assert.Equal(first,handler.Payload);
        using var payload=JsonDocument.Parse(first);Assert.Equal(id.ToString("D"),payload.RootElement.GetProperty("request_id").GetString());
        Assert.Equal(Form().Token,payload.RootElement.GetProperty("token").GetString());
        Assert.Equal("7",payload.RootElement.GetProperty("value").GetString());Assert.Equal(2,handler.Calls);
    }
    [Theory]
    [InlineData("https://example.org/execute","7")] [InlineData("https://wdttplus.ru/opaque/execute","99")]
    public async Task Invalid_origin_or_input_never_reaches_network(string url,string value)
    {
        var handler=new Handler(HttpStatusCode.OK,"{}");using var gateway=new RemoteGateway(handler);
        await Assert.ThrowsAsync<ProfileEditException>(()=>gateway.ExecuteFormAsync(Form(url),Guid.NewGuid(),value));Assert.Equal(0,handler.Calls);
    }
    [Theory]
    [InlineData(302)] [InlineData(500)]
    public async Task Rejection_has_no_automatic_retry_or_secret_output(int status)
    {
        var handler=new Handler((HttpStatusCode)status,"{\"detail\":\"private diagnostic\"}");using var gateway=new RemoteGateway(handler);
        var error=await Assert.ThrowsAsync<ProfileEditException>(()=>gateway.ExecuteFormAsync(Form(),Guid.NewGuid(),"7"));
        Assert.Equal("Сервис недоступен",error.Message);Assert.Equal(1,handler.Calls);
    }

    [Theory]
    [InlineData(403, "Действие устарело")]
    [InlineData(409, "предыдущего запроса")]
    [InlineData(422, "Неверный ввод")]
    [InlineData(429, "Слишком много запросов")]
    public async Task Failure_kind_is_visible_without_raw_backend_details(int status, string message)
    {
        var handler = new Handler((HttpStatusCode)status, "{\"detail\":\"private diagnostic\"}");
        using var gateway = new RemoteGateway(handler);
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => gateway.ExecuteFormAsync(Form(), Guid.NewGuid(), "7"));
        Assert.Contains(message, error.Message); Assert.DoesNotContain("private diagnostic", error.Message); Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("30", "30 сек.")]
    [InlineData("61", "2 мин.")]
    [InlineData("600", "10 мин.")]
    [InlineData("invalid", "Подождите немного")]
    [InlineData("9999999999999999999999999999999", "Подождите немного")]
    public async Task Rate_limit_uses_bounded_server_delay_without_replaying_the_request(string header, string expected)
    {
        var handler = new Handler(HttpStatusCode.TooManyRequests, "{}", header);
        using var gateway = new RemoteGateway(handler);
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => gateway.ExecuteFormAsync(Form(), Guid.NewGuid(), "7"));
        Assert.Contains(expected, error.Message); Assert.Equal(1, handler.Calls);
    }
}

using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class RemoteProfileActionTests
{
    [Fact]
    public void ExchangeHelpIsOptionalBoundedAndSeparateFromShortDescription()
    {
        var exchange = new { action = new { available = true, token = Token, label = "Открыть",
            message = "Краткое описание", help = "Первый абзац\r\n\r\nВторой\0" + new string('x', 700) } };
        var parsed = RemoteDocuments.ParseExchangeResult(JsonSerializer.Serialize(new { version = 1, exchange }));
        Assert.Equal("Краткое описание", parsed.Message);
        Assert.Contains("Первый абзац\n\nВторой", parsed.Help);
        Assert.DoesNotContain('\0', parsed.Help); Assert.True(parsed.Help.Length <= 600);
        Assert.Equal("", RemoteDocuments.ParseExchangeResult(JsonSerializer.Serialize(new { version = 1, exchange = Exchange() })).Help);
    }
    [Fact]
    public void MultilineHelpKeepsParagraphsWhileControlCharactersAreRemoved()
    {
        var action = new { available = true, payload = Payload, url = "https://example.org/exact", label = "Открыть\0\n",
            help_intro = "Введение\r\n\r\nОписание\0", help_steps = "1. Первый шаг.\r\n\r\n2. Второй шаг.\u001b" };
        var status = RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new { version = 1, allow_connect = true, cached_action = action }));
        Assert.Equal("Открыть", status.CachedAction!.Label);
        Assert.Equal("Введение\n\nОписание", status.CachedAction.HelpIntro);
        Assert.Equal("1. Первый шаг.\n\n2. Второй шаг.", status.CachedAction.HelpSteps);
    }
    private static string Payload = "opaque.synthetic.payload.123456789";
    private static string Token = new('t', 32);
    private static object Cached(string url = "https://example.org/exact?state=opaque", string? payload = null) => new {
        available = true, payload = payload ?? Payload, url, fallback = "https://example.net/fallback", title = "Заголовок", label = "Открыть",
        message = "Действие\0", clipboard_label = "Данные", copied_message = "Скопировано", help_steps = "Инструкция" };
    private static object Exchange(string? token = null) => new { submit = new { available = true, token = token ?? Token },
        action = new { available = true, token = Token, label = "Получить", message = "Описание" } };
    [Fact]
    public void StatusCarriesBoundPresentationWithoutInterpretingPayload()
    {
        var status = RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new { version = 1, allow_connect = false, cached_action = Cached(), exchange = Exchange() }));
        Assert.Equal(Payload, status.CachedAction!.Payload); Assert.Equal("Действие", status.CachedAction.Message);
        Assert.Equal("https://example.org/exact?state=opaque", status.CachedAction.Url);
        Assert.True(status.Exchange!.SubmitAvailable); Assert.True(status.Exchange.ActionAvailable);
        Assert.DoesNotContain(Payload, status.CachedAction.ToString()); Assert.DoesNotContain(Token, status.Exchange.ToString());
    }
    [Theory]
    [InlineData("http://example.org", null)] [InlineData("https://u:p@example.org", null)]
    [InlineData("https://example.org:444", null)] [InlineData("file:///tmp/page", null)]
    [InlineData("https://example.org", "short")] [InlineData("https://example.org", "opaque payload contains spaces")]
    public void InvalidAvailableCachedActionRejectsEntireResponse(string url, string? payload)
    {
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new { version = 1, allow_connect = true, cached_action = Cached(url, payload) })));
    }
    [Fact]
    public void PayloadAndTokensAreBoundedAndDuplicateKeysRejected()
    {
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new { version = 1, allow_connect = true, cached_action = Cached(payload: new string('a',513)) })));
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseExchangeResult(JsonSerializer.Serialize(new { version = 1, exchange = Exchange("short") })));
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseExchangeResult("{\"version\":1,\"exchange\":{},\"exchange\":{}}"));
    }
    [Fact]
    public void OmissionPreservesPresentationAndExplicitUnavailableRevokesIt()
    {
        var omitted = RemoteDocuments.ParseStatus("{\"version\":1,\"allow_connect\":true}"); Assert.Null(omitted.Exchange); Assert.Null(omitted.CachedAction);
        var revoked = RemoteDocuments.ParseStatus("{\"version\":1,\"allow_connect\":false,\"cached_action\":{\"available\":false},\"exchange\":{}}");
        Assert.False(revoked.CachedAction!.Available); Assert.False(revoked.Exchange!.ActionAvailable); Assert.Equal("",revoked.Exchange.ActionToken);
    }
    [Fact]
    public void UnavailableAccessCannotSupplyExecutableActions()
    {
        var delivery = RemoteDocuments.Parse(JsonSerializer.Serialize(new { version = 1, type = "update", binding = Token,
            document = "wdtt://connect?v=1&dtls=56000&wg=56001&local=9000&hashes=synthetic", access = new { available = false, cached_action = Cached(), exchange = Exchange() } }));
        Assert.False(delivery.CachedAction!.Available); Assert.False(delivery.Exchange!.SubmitAvailable);
    }
    [Fact]
    public void ExchangeReplyMustBeVersionedAndReturnOnlyTrustedDocumentLinks()
    {
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseExchangeResult("{\"version\":1}"));
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseActionDocument("{\"version\":1,\"document\":\"https://example.org/c/abcdef\"}"));
        Assert.Equal("https://wdttplus.ru/c/abcdef", RemoteDocuments.ParseActionDocument("{\"version\":1,\"document\":\"https://wdttplus.ru/c/abcdef?open=3\"}"));
    }
}

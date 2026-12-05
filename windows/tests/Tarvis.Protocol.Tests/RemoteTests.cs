using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class RemoteTests
{
    [Theory]
    [InlineData("http://wdttplus.ru/c/abcdef")]
    [InlineData("https://wdttplus.ru.evil.example/c/abcdef")]
    [InlineData("https://user@wdttplus.ru/c/abcdef")]
    [InlineData("https://wdttplus.ru:444/c/abcdef")]
    [InlineData("https://wdttplus.ru/c/abcdef?redirect=elsewhere")]
    [InlineData("https://wdttplus.ru/c/abcdef#fragment")]
    [InlineData("https://wdttplus.ru/c/abc%2Fdef")]
    public void RejectsUntrustedEntry(string link) => Assert.Throws<FormatException>(() => RemoteDocuments.DocumentLink(link));

    [Fact]
    public void NavigationMarkerIsRemoved() => Assert.Equal("https://wdttplus.ru/c/abcdef", RemoteDocuments.DocumentLink("https://wdttplus.ru/c/abcdef?open=123").AbsoluteUri);

    [Theory]
    [InlineData("https://wdttplus.ru/c/abcdef")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef%3Fopen%3D123")]
    public void BrowserActivationReturnsOnlyTheTrustedDocument(string link) =>
        Assert.Equal("https://wdttplus.ru/c/abcdef", RemoteDocuments.ActivationDocument(link).AbsoluteUri);

    [Theory]
    [InlineData("wdtt://return?document=https%3A%2F%2Fevil.example%2Fc%2Fabcdef")]
    [InlineData("wdtt://return?document=http%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef&document=other")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef&extra=1")]
    [InlineData("wdtt://return/path?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    [InlineData("wdtt://user@return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    [InlineData("wdtt://return:443?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef#x")]
    [InlineData("wdtt://return?document=%xy")]
    [InlineData("wdtt://return")]
    public void BrowserActivationRejectsAmbiguousOrUntrustedTargets(string link) =>
        Assert.Throws<FormatException>(() => RemoteDocuments.ActivationDocument(link));

    [Fact]
    public void BaseCannotSmuggleHashes()
    {
        string body = JsonSerializer.Serialize(new { version = 1, type = "base", document = "wdtt://connect?v=1&host=vpn.example&dtls=56000&wg=56001&local=9000&password=test&hashes=hash" });
        Assert.Throws<FormatException>(() => RemoteDocuments.Parse(body));
    }
    [Fact]
    public void UpdateRequiresBindingAndCannotAddContinuation()
    {
        var body = new { version = 1, type = "update", document = "wdtt://connect?v=1&host=&dtls=56000&wg=56001&local=9000&password=&hashes=hash", binding = new string('b', 32) };
        Assert.Equal("hash", RemoteDocuments.Parse(JsonSerializer.Serialize(body)).Connection!.Hashes);
        Assert.Throws<FormatException>(() => RemoteDocuments.Parse(JsonSerializer.Serialize(body with { binding = "" })));
        using var root = JsonDocument.Parse(JsonSerializer.Serialize(body));
        var copy = root.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()); copy["continuation"] = new { available = false };
        Assert.Throws<FormatException>(() => RemoteDocuments.Parse(JsonSerializer.Serialize(copy)));
    }
}

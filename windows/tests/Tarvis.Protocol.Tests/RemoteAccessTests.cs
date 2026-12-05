using System.Text.Json;
using Tarvis.Protocol;
namespace Tarvis.Protocol.Tests;
public sealed class RemoteAccessTests
{
    [Theory]
    [InlineData("normal", "normal")][InlineData("warning", "warning")][InlineData("error", "error")]
    [InlineData("unexpected", "")]
    public void OptionalPresentationFieldsStaySeparateAndDoNotGrantAccess(string severity, string expected)
    {
        var status = RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new { version=1, allow_connect=false,
            severity, detail=new { label="Дата", value="09.11.2026\0" } }));
        Assert.False(status.AllowConnect); Assert.Equal(expected, status.Severity);
        Assert.Equal("Дата", status.DetailLabel); Assert.Equal("09.11.2026", status.DetailValue);
        Assert.Equal("Дата 09.11.2026", status.Detail);
    }

    [Fact]
    public void BaseKeepsSetupAndAccessBindingsSeparate()
    {
        var parsed = RemoteDocuments.Parse(JsonSerializer.Serialize(new { version=1,type="base",
            document="wdtt://connect?v=1&host=vpn.example&dtls=56000&wg=56001&local=9000&password=fixture",
            binding=new string('s',48), access=new {available=true,key=new string('k',32),url="https://wdttplus.ru/opaque/access",binding=new string('a',32),status=new {allow_connect=false}} }));
        Assert.NotEqual(parsed.Binding,parsed.CapabilityBinding); Assert.False(parsed.InitialStatus!.AllowConnect);
    }
    [Theory]
    [InlineData("{\"version\":1,\"allow_connect\":true,\"allow_connect\":false}")]
    [InlineData("{\"version\":1,\"allow_connect\":\"true\"}")]
    [InlineData("{\"version\":2,\"allow_connect\":true}")]
    [InlineData("{\"version\":1,\"allow_connect\":true,\"profile\":{\"update_available\":true,\"revision\":0,\"document\":\"https://wdttplus.ru/c/abcdef\"}}")]
    public void AmbiguousOrUnversionedStatusIsRejected(string body) => Assert.Throws<FormatException>(()=>RemoteDocuments.ParseStatus(body));
    [Theory]
    [InlineData("http://example.org/action")][InlineData("file:///tmp/test")]
    [InlineData("https://user:pass@example.org/action")][InlineData("https://example.org:444/action")]
    public void UnsafeBrowserTargetsRejected(string url) => Assert.Throws<FormatException>(()=>RemoteDocuments.ParseLaunch(JsonSerializer.Serialize(new {url})));
    [Fact]
    public void CompletionRequiresTrustedDocumentAndKnownState()
    {
        Assert.Equal(("pending",""),RemoteDocuments.ParseCompletion("{\"version\":1,\"state\":\"pending\"}"));
        Assert.Throws<FormatException>(()=>RemoteDocuments.ParseCompletion("{\"version\":1,\"state\":\"ready\",\"document\":\"https://evil.example/c/abcdef\"}"));
        Assert.Throws<FormatException>(()=>RemoteDocuments.ParseCompletion("{\"version\":1,\"state\":\"retry_action\"}"));
    }
    [Fact]
    public void BrowserAddressIsPreservedAndCompletionNeverLeavesTrustedHost()
    {
        const string url="https://example.org/action?state=opaque#fragment";
        Assert.Equal(url,RemoteDocuments.ParseLaunch(JsonSerializer.Serialize(new {url})).Url);
        Assert.Throws<FormatException>(()=>RemoteDocuments.ParseLaunch(JsonSerializer.Serialize(new {url,completion=new {key=new string('k',32),url="https://evil.example/status",expires=2000000000}})));
    }
}

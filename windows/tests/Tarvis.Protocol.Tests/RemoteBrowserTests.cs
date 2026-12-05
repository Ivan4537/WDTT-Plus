using System.Text.Json.Nodes;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class RemoteBrowserTests
{
    private static JsonObject Launch() => JsonNode.Parse("""
        {"url":"https://example.org/opaque","browser":{
          "url":"https://example.org/opaque","source":"https://wdttplus.ru/opaque/","context":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "compatible":{"url":"https://wdttplus.ru/alternative?key=opaque","source":"https://wdttplus.ru/alternative","context":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "callbacks":["opaque://example.org/return","https://example.org/return"],
            "resources":[{"url":"https://wdttplus.ru/local","target":"https://example.org/execution","once":true}]}}}
        """)!.AsObject();
    [Fact]
    public void BoundedExecutionPresentationKeepsTargetsAndDoesNotExposeThemInToString()
    {
        var view = RemoteDocuments.ParseLaunch(Launch().ToJsonString()).Browser!;
        Assert.Equal(2, view.Compatible!.Callbacks.Count); Assert.True(view.Compatible.Resources[0].Once);
        Assert.DoesNotContain("example.org", view.ToString());
        Assert.Null(RemoteDocuments.ParseLaunch("{\"url\":\"https://example.org/opaque\"}").Browser);
    }
    [Theory]
    [InlineData("source", "https://evil.invalid/opaque")]
    [InlineData("source", "https://wdttplus.ru/opaque?key=opaque")]
    [InlineData("url", "http://example.org/opaque")]
    [InlineData("context", "short")]
    public void RejectsUnsafePageOrChannel(string field, string value)
    {
        var root = Launch(); root["browser"]![field] = value;
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseLaunch(root.ToJsonString()));
    }
    [Fact]
    public void RejectsRecursiveAlternativesDuplicateResourcesAndForeignProtectedTarget()
    {
        var root = Launch(); var alternative = root["browser"]!["compatible"]!;
        alternative["compatible"] = alternative.DeepClone();
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseLaunch(root.ToJsonString()));
        root = Launch(); var resources = root["browser"]!["compatible"]!["resources"]!.AsArray();
        resources.Add(resources[0]!.DeepClone());
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseLaunch(root.ToJsonString()));
        root = Launch(); root["browser"]!["compatible"]!["resources"]![0]!["protected"] = true;
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseLaunch(root.ToJsonString()));
    }
}

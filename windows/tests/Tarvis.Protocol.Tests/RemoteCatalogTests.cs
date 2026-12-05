using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;
public sealed class RemoteCatalogTests
{
    [Fact]
    public void OptionalCatalogContainsOnlyGenericPlacementsAndDoesNotInterpretExtraMetadata()
    {
        var actions = RemoteDocuments.ParseCatalog("""{"version":1,"actions":{"profile":{"title":"Действие","message":"Описание","label":"Открыть","url":"https://example.org/opaque","compact_button_visible":false},"unknown":{"internal":"ignored"}}}""");
        var action = Assert.Single(actions); Assert.Equal("profile", action.Placement); Assert.False(action.ButtonVisible);
        Assert.DoesNotContain("example.org", action.ToString());
    }
    [Theory]
    [InlineData("http://example.org/opaque")] [InlineData("https://user@example.org/opaque")] [InlineData("file:///tmp/local")]
    public void RejectsUnsafeCatalogNavigation(string url) => Assert.Throws<FormatException>(() => RemoteDocuments.ParseCatalog(System.Text.Json.JsonSerializer.Serialize(new {
        version = 1, actions = new { about = new { title = "Действие", message = "Описание", label = "Открыть", url } } })));
    [Fact]
    public void EmbeddedTargetsRemainExactAndOpaque()
    {
        var launch = RemoteDocuments.ParseLaunch("""{"url":"https://example.org/opaque","embedded":{"url":"https://example.org/opaque?encoded=a%2Fb#fragment","fallback":"https://example.org/second?encoded=c%2Fd","context":"ignored"}}""");
        Assert.Equal("https://example.org/opaque?encoded=a%2Fb#fragment", launch.EmbeddedUrl);
        Assert.Equal("https://example.org/second?encoded=c%2Fd", launch.EmbeddedFallback);
        Assert.Empty(RemoteDocuments.ParseLaunch("""{"url":"https://example.org/opaque"}""").EmbeddedUrl);
    }
    [Theory]
    [InlineData("tunnel", "tunnel")][InlineData("about", "about")][InlineData("unknown", "")]
    public void DetailDestinationIsLimitedToGenericCatalogPlacements(string destination, string expected)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new { version = 1, actions = new { profile = new {
            title = "Действие", message = "Описание", label = "Открыть", url = "https://example.org/opaque", details_placement = destination } } });
        Assert.Equal(expected, Assert.Single(RemoteDocuments.ParseCatalog(json)).DetailsPlacement);
    }
}

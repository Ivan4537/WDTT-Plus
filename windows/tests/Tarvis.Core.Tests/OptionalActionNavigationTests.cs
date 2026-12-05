using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class OptionalActionNavigationTests
{
    [Fact]
    public void InformationalCardTargetsMatchingFullCardWithoutInterpretingItsUrl()
    {
        var hint = new RemoteOptionalAction("profile", "Hint", "Text", "", "https://example.org/opaque/a", "", false);
        var other = new RemoteOptionalAction("about", "Other", "Text", "Open", "https://example.org/opaque/b", "", true);
        var full = new RemoteOptionalAction("tunnel", "Full", "Text", "Open", hint.Url, "", true);
        Assert.Equal("tunnel", OptionalActionNavigation.Destination(hint, [other, full, hint]));
        Assert.Null(OptionalActionNavigation.Destination(hint, [other, hint]));
        Assert.Equal("about", OptionalActionNavigation.Destination(hint with { DetailsPlacement = "about" }, [other, full, hint]));
        Assert.Null(OptionalActionNavigation.Destination(hint with { DetailsPlacement = "untrusted-page" }, [other, hint]));
    }
}

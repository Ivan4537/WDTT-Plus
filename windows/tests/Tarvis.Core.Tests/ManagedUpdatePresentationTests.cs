using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ManagedUpdatePresentationTests
{
    [Theory]
    [InlineData(0, 0, 1, false, false)]
    [InlineData(0, 1, 1, false, false)]
    [InlineData(1, 2, 2, false, false)]
    [InlineData(0, 0, 1, true, true)]
    [InlineData(1, 2, 2, true, true)]
    [InlineData(2, 2, 1, true, false)]
    public void OnlyExplicitNonStaleDocumentOffersAnUpdate(long local, long pending, long remote, bool document, bool offered)
    {
        var profile = new Profile { Revision = local, PendingRevision = pending };
        var status = new RemoteAccessStatus { Revision = remote, UpdateDocument = document ? "https://wdttplus.ru/c/abcdef" : "" };
        var result = ManagedUpdatePresentation.Create(profile, status);
        Assert.Equal(offered, result.Available); Assert.Equal(offered, result.Required);
        if (!offered) Assert.DoesNotContain("Примените", result.Message);
    }

    [Fact]
    public void StoredPendingRevisionNeedsStatusCheckBeforeShowingUpdateButton()
    {
        var result = ManagedUpdatePresentation.Create(new() { Revision = 0, PendingRevision = 1 }, null);
        Assert.True(result.Required); Assert.False(result.Available);
        Assert.Contains("Проверьте доступ", result.Message);
    }
}

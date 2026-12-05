using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class BrowserPresentationTests
{
    [Theory]
    [InlineData("https://www.vk.ru/login?opaque=1", true)]
    [InlineData("https://id.vk.ru/authorize", true)]
    [InlineData("https://login.vk.com/opaque", true)]
    [InlineData("https://vk.ru/login/continue", true)]
    [InlineData("https://m.vk.ru/app123?opaque=1", false)]
    [InlineData("https://vk.ru/login-unrelated", false)]
    [InlineData("https://id.vk.ru.foreign.example/authorize", false)]
    [InlineData("https://user@id.vk.ru/authorize", false)]
    [InlineData("http://id.vk.ru/authorize", false)]
    public void OnlyOfficialLoginPagesRevealThePrimaryBrowser(string url, bool expected) =>
        Assert.Equal(expected, BrowserSession.IsAuthenticationPage(url));

    [Theory]
    [InlineData("https://vk.ru/app123?opaque=1#full-state")]
    [InlineData("https://m.vk.ru/app123?opaque=1#full-state")]
    [InlineData("https://www.vk.ru/app123?opaque=1#full-state")]
    public void MobileLoginReturnCanEnterTheExactServerContainer(string url)
    {
        Assert.True(BrowserSession.IsLanding(url, "https://vk.ru/app123?opaque=1#full-state"));
        Assert.False(BrowserSession.IsLanding(url.Replace("app123", "app456"), "https://vk.ru/app123"));
    }

    [Theory]
    [InlineData(1280, 667, 448)]
    [InlineData(1024, 768, 900)]
    [InlineData(760, 580, 448)]
    [InlineData(400, 500, 960)]
    [InlineData(2560, 1440, 448)]
    public void LoginUsesAvailableHeightAndFitsSmallOwner(double width, double height, double requested)
    {
        var viewport = BrowserViewport.Fit(width, height, requested);
        Assert.InRange(viewport.Width, 1, width - 80);
        Assert.InRange(viewport.Height, 1, height - 184);
        if (width >= 800) Assert.True(viewport.Width >= 720);
        if (height >= 800) Assert.True(viewport.Height > 460);
    }

    [Theory]
    [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(0)] [InlineData(-1)]
    public void InvalidOwnerSizeIsRejected(double width) => Assert.Throws<ArgumentOutOfRangeException>(() => BrowserViewport.Fit(width, 800, 760));

    [Fact]
    public void EnlargedNativeTitleAndButtonsReducePageWithoutMovingButtonsOffScreen()
    {
        var normal = BrowserViewport.Fit(1024, 667, 760);
        var scaled = BrowserViewport.Fit(1024, 667, 760, 250);
        Assert.Equal(normal.Width, scaled.Width);
        Assert.Equal(667, scaled.Height + 250);
        Assert.True(scaled.Height < normal.Height);
        Assert.Throws<ArgumentOutOfRangeException>(() => BrowserViewport.Fit(1024, 667, 760, double.NaN));
    }

    private const string Nonce = "synthetic-nonce";
    private static string Signal(string status, object? code = null, string nonce = Nonce) =>
        JsonSerializer.Serialize(new { kind = "wdtt-verification", nonce, status, code });

    [Fact]
    public void DefinitiveRejectionIsDistinctFromNetworkFailureAndHttpFailure()
    {
        const string page = "https://id.vk.ru/opaque";
        Assert.Contains("код 14", BrowserVerification.Read(page, Signal("rejected", 14), Nonce));
        Assert.Contains("ВК подтвердил", BrowserVerification.Read(page, Signal("accepted"), Nonce));
        Assert.Contains("не получил ответ", BrowserVerification.Read(page, Signal("network"), Nonce));
        Assert.Contains("HTTP 429", BrowserVerification.Read(page, Signal("http", 429), Nonce));
    }

    [Theory]
    [InlineData("https://wdttplus.ru/opaque")]
    [InlineData("https://id.vk.ru.foreign.example/opaque")]
    [InlineData("https://user@id.vk.ru/opaque")]
    [InlineData("http://id.vk.ru/opaque")]
    public void OtherSourcesCannotPresentProviderVerificationStatus(string source) =>
        Assert.Null(BrowserVerification.Read(source, Signal("rejected", 14), Nonce));

    [Fact]
    public void OldNonceAndArbitraryTextNeverBecomeAUserFacingError()
    {
        const string page = "https://id.vk.ru/opaque";
        foreach (string json in new[] { Signal("rejected", 14, "old"), Signal("unknown"), Signal("accepted", 14), Signal("http", 200),
            Signal("rejected", "sensitive-data"), Signal("rejected", -1), Signal("rejected", 1000000), "[]", "{}", "null", new string('x', 513) })
            Assert.Null(BrowserVerification.Read(page, json, Nonce));
    }
}

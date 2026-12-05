using System.Text.Json;

namespace Tarvis.Core.Tests;

public sealed class VkAccountUiPolicyTests
{
    [Fact]
    public void WorkerWarningRearmsAfterReturningToEighteenAndWaitsForRelease()
    {
        var warning = new VkAccountPowerWarning();
        warning.Change(9); warning.Change(18); warning.Change(27);
        Assert.True(warning.Finish(27));
        warning.Change(27); Assert.False(warning.Finish(36));
        warning.Change(36); Assert.False(warning.Finish(18));
        warning.Change(18); Assert.True(warning.Finish(27));
        Assert.False(warning.Finish(27));
        warning.Change(9); warning.Reset(); Assert.False(warning.Finish(27));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("null", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    public void OfficialAvatarAcceptsOptionalPhotoFlagWithoutBreakingLogin(string flag, bool expected)
    {
        using var json = JsonDocument.Parse("{\"has_photo\":" + flag + ",\"photo_100\":\"https://sun1-26.vkuserphoto.ru/a\"}");
        Assert.Equal(expected, VkAvatarImage.PhotoUrl(json.RootElement).Length > 0);
    }

    [Theory]
    [InlineData("https://sun1-26.vkuserphoto.ru/a", true)]
    [InlineData("https://sun1-1.userapi.com/a", true)]
    [InlineData("http://sun1-26.vkuserphoto.ru/a", false)]
    [InlineData("https://sun1-26.vkuserphoto.ru.evil.example/a", false)]
    [InlineData("https://evil.example@sun1-26.vkuserphoto.ru/a", false)]
    [InlineData("https://sun1-26.vkuserphoto.ru:8443/a", false)]
    [InlineData("https://sun1-26.vkuserphoto.ru/a#fragment", false)]
    public void AvatarUrlRejectsUntrustedHostsRedirectTargetsAndCredentials(string url, bool expected) =>
        Assert.Equal(expected, VkAvatarImage.TrustedUrl(url));
}

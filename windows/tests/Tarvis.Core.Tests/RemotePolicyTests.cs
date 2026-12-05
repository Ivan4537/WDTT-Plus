using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RemotePolicyTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void LaunchOrderPreservesExactOpaqueTargets(bool fallbackFirst)
    {
        var launch = new RemoteLaunch { Url = "https://example.org/view?hash=state%3Dtest#state=test",
            Fallback = "https://login.example.org/signin?to=YWJjZA--&next=a%2Bb%3D" };
        var targets = RemoteProfileRules.LaunchTargets(launch, fallbackFirst);
        Assert.Equal(fallbackFirst ? new[] { launch.Fallback, launch.Url } : new[] { launch.Url, launch.Fallback }, targets);
        Assert.Single(RemoteProfileRules.LaunchTargets(new() { Url = launch.Url }, fallbackFirst));
        Assert.Single(RemoteProfileRules.LaunchTargets(new() { Url = launch.Url, Fallback = launch.Url }, fallbackFirst));
        Assert.Throws<FormatException>(() => RemoteProfileRules.LaunchTargets(new() { Url = launch.Url, Fallback = "http://unsafe.example/" }, fallbackFirst));
        Assert.Throws<FormatException>(() => RemoteProfileRules.LaunchTargets(new() { Url = "file:///unsafe", Fallback = launch.Fallback }, fallbackFirst));
    }
    [Fact]
    public void UpdateCannotCrossProfilesOrOverwriteNewerRevision()
    {
        var profile = new Profile { Managed = true, Binding = new string('b',32), Revision = 8 };
        var update = new RemoteDelivery { Kind = "update", Binding = profile.Binding, Revision = 9, Connection = new() };
        RemoteProfileRules.ValidateUpdate(profile, update, profile.Binding, 8);
        Assert.Throws<ProfileEditException>(() => RemoteProfileRules.ValidateUpdate(profile, update, "another", 8));
        Assert.Throws<ProfileEditException>(() => RemoteProfileRules.ValidateUpdate(profile, update, profile.Binding, 7));
        profile.Revision = 10;
        Assert.Throws<ProfileEditException>(() => RemoteProfileRules.ValidateUpdate(profile, update, profile.Binding, 10));
        Assert.False(RemoteProfileRules.CanExport(profile));
    }
    [Fact]
    public void PendingUpdateBlocksConnectionButSelfHostedIsIndependent()
    {
        Assert.False(RemoteProfileRules.CanStart(true, true, 4, 5));
        Assert.False(RemoteProfileRules.CanStart(true, false, 4, null));
        Assert.True(RemoteProfileRules.CanStart(false, false, 4, 5));
    }
    [Fact]
    public void ExpiredContinuationCannotLaunch()
    {
        Assert.False(RemoteProfileRules.CanContinue(new string('k', 32), "https://wdttplus.ru/opaque", true, 100, 100));
        Assert.True(RemoteProfileRules.CanContinue(new string('k', 32), "https://wdttplus.ru/opaque", true, 101, 100));
    }
}

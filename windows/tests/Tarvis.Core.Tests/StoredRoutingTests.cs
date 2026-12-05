using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class StoredRoutingTests
{
    [Fact]
    public void InactiveListsSurviveCopyAndRestartButNeverEnterRuntimeInstructions()
    {
        var store = new ProfileStore();
        var profile = store.Profiles[0];
        profile.Connection = new() { Host = "vpn.example.org", Password = "synthetic", Hashes = "synthetic-hash" };
        profile.Mode = "vpn";
        profile.Routing = new() { Rules = ["unfinished-address"], Applications = new() { Paths = [@"C:\Programs\Chosen.exe"] } };
        var saved = JsonSerializer.Deserialize<ProfileStore>(JsonSerializer.Serialize(ProfileEdits.Copy(store, 0, 1)))!;
        Assert.Equal(profile.Routing.Rules, saved.Profiles[1].Routing.Rules);
        Assert.Equal(profile.Routing.Applications.Paths, saved.Profiles[1].Routing.Applications.Paths);
        var start = RuntimeSettings.CreateStart(saved, 1);
        Assert.Empty(start.Routing.Rules); Assert.Empty(start.Routing.Applications.Paths);
        Assert.Single(saved.Profiles[1].Routing.Rules); Assert.Single(saved.Profiles[1].Routing.Applications.Paths);
        saved.Profiles[1].Routing.Mode = "include";
        Assert.Throws<ArgumentException>(() => RuntimeSettings.CreateStart(saved, 1));
    }

    [Theory]
    [InlineData("include", "include", "apps_include_include")]
    [InlineData("include", "exclude", "apps_exclude_include")]
    [InlineData("exclude", "include", "apps_include_exclude")]
    [InlineData("exclude", "exclude", "apps_exclude_exclude")]
    public void BothListsRemainActiveAndDescribeTheirActualCombination(string addresses, string applications, string code)
    {
        var routing = new RoutingOptions { Mode = addresses, Rules = ["192.0.2.0/24"],
            Applications = new() { Mode = applications, Paths = [@"C:\Programs\Chosen.exe"] } };
        var active = RoutingRules.Active(routing);
        Assert.Equal(addresses, active.Mode); Assert.Equal(applications, active.Applications.Mode);
        Assert.Single(active.Rules); Assert.Single(active.Applications.Paths);
        Assert.True(RoutingPresentation.Combined(active)); Assert.Equal(code, RoutingPresentation.Code(active));
        Assert.NotEqual(RoutingPresentation.Description("all"), RoutingPresentation.Description(code));
    }
}

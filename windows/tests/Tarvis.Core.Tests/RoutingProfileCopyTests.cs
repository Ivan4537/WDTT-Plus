using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RoutingProfileCopyTests
{
    [Fact]
    public void CopyRetainsDormantListsAndChangesOnlyTargetRoutingIncludingForManagedTarget()
    {
        var store = new ProfileStore { StorageRevision = 8, SelectedSlot = 0 };
        var target = store.Profiles[1]; target.Managed = true; target.Binding = "synthetic-binding"; target.Revision = 9;
        target.Connection.Password = "target-credential"; target.Name = "Target";
        target.TrustedNetworks.Ssids = ["Private LAN"];
        var routing = new RoutingOptions { Rules = ["unfinished-local-draft"], Dns = "1.1.1.1",
            Applications = new() { Paths = [@"C:\Programs\Chosen.exe"] } };
        string before = JsonSerializer.Serialize(store);
        var copied = RoutingProfileCopy.Create(store, 0, 1, routing);
        Assert.Equal(routing.Rules, copied.Profiles[1].Routing.Rules);
        Assert.Equal(routing.Applications.Paths, copied.Profiles[1].Routing.Applications.Paths);
        Assert.Equal("1.1.1.1", copied.Profiles[1].Routing.Dns);
        var comparison = ProfileEdits.Clone(copied); comparison.Profiles[1].Routing = target.Routing;
        Assert.Equal(before, JsonSerializer.Serialize(comparison));
        copied.Profiles[1].Routing.Rules[0] = "changed";
        Assert.Equal("unfinished-local-draft", routing.Rules[0]);
        Assert.Equal(before, JsonSerializer.Serialize(store));
    }
    [Fact]
    public void ReplacementRecognizesInactiveListsDnsAndModesButSkipsIdenticalSettings()
    {
        var empty = new RoutingOptions();
        Assert.False(RoutingProfileCopy.NeedsConfirmation(empty, new() { Dns = "1.1.1.1" }));
        foreach (var configured in new RoutingOptions[] { new() { Rules = ["draft"] }, new() { Dns = "1.1.1.1" },
            new() { Mode = "exclude" }, new() { Applications = new() { Paths = [@"C:\Programs\Chosen.exe"] } } })
        {
            Assert.True(RoutingProfileCopy.NeedsConfirmation(configured, empty));
            Assert.False(RoutingProfileCopy.NeedsConfirmation(configured, configured));
        }
    }
    [Fact]
    public void InvalidActiveRulesAndWrongDestinationNeverMutateSourceStore()
    {
        var store = new ProfileStore(); string before = JsonSerializer.Serialize(store);
        Assert.Throws<ArgumentException>(() => RoutingProfileCopy.Create(store, 0, 1, new() { Mode = "include", Rules = ["unfinished"] }));
        Assert.Throws<ProfileEditException>(() => RoutingProfileCopy.Create(store, 0, 0, new()));
        Assert.Throws<ProfileEditException>(() => RoutingProfileCopy.Create(store, 0, 3, new()));
        Assert.Equal(before, JsonSerializer.Serialize(store));
    }
}

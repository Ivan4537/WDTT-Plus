using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class VpnDnsPresetsTests
{
    [Theory]
    [InlineData("")]
    [InlineData("1.1.1.1,1.0.0.1")]
    [InlineData("8.8.8.8,8.8.4.4")]
    [InlineData("192.0.2.53,198.51.100.53")]
    public void ExistingSelectionSurvivesExpandedList(string saved)
    {
        var selection = VpnDnsPresets.ForSaved(saved);
        Assert.Equal(saved, VpnDnsPresets.Value(selection, saved));
        Assert.Equal(saved.StartsWith("192.0.2."), selection.Custom);
    }

    [Fact]
    public void AllPresetsRoundTripThroughProfileAndRuntime()
    {
        foreach (var preset in VpnDnsPresets.All.Where(x => !x.Custom))
        {
            var store = new ProfileStore();
            store.Profiles[0].Connection = new() { Host = "example.org", Password = "synthetic", Hashes = "synthetic-hash" };
            store.Profiles[0].Routing.Dns = VpnDnsPresets.Value(preset, "ignored");
            var copy = ProfileEdits.Copy(store, 0, 1);
            var start = RuntimeSettings.CreateStart(copy, 1);
            Assert.Equal(preset.Addresses, start.Routing.Dns);
            Assert.Same(preset, VpnDnsPresets.ForSaved(start.Routing.Dns));
        }
    }
}

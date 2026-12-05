using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class TrustedNetworksTests
{
    [Theory]
    [InlineData("\r")] [InlineData("\n")] [InlineData("\r\n")]
    public void NativeAndFileLineEndingsPreserveExactNames(string separator) =>
        Assert.Equal(new[] { " Home ", "Дом", "Home,Guest" }, TrustedNetworks.ParseLines(" Home " + separator + "Дом" + separator + "Home,Guest" + separator));
    [Theory]
    [InlineData("Home", true)] [InlineData("home", false)] [InlineData(" Home", false)]
    [InlineData("Home ", false)] [InlineData("", false)] [InlineData(null, false)]
    [InlineData("Home\n", false)] [InlineData("Home\uFFFD", false)]
    public void MatchIsExactAndUnknownNetworkNeverDisablesProtection(string? ssid, bool expected) =>
        Assert.Equal(expected, TrustedNetworks.Matches(new() { Enabled = true, Ssids = ["Home"] }, ssid));

    [Theory]
    [InlineData(" ")] [InlineData("Домашняя сеть")] [InlineData("Home,Guest")]
    public void NamesAreNotTrimmedNormalizedOrSplitOnCommas(string ssid)
    {
        var value = new TrustedNetworkOptions { Enabled = true, Ssids = [ssid] };
        TrustedNetworks.Validate(value); Assert.True(TrustedNetworks.Matches(value, ssid));
        value.Enabled = false; Assert.False(TrustedNetworks.Matches(value, ssid));
    }
    [Fact]
    public void LimitsUseUtf8BytesAndMalformedNamesAreRejected()
    {
        Assert.True(TrustedNetworks.ValidSsid(new string('я', 16)));
        Assert.False(TrustedNetworks.ValidSsid(new string('я', 17)));
        Assert.True(TrustedNetworks.ValidSsid(new string('a', 32)));
        Assert.False(TrustedNetworks.ValidSsid(new string('a', 33)));
        Assert.False(TrustedNetworks.ValidSsid("\uD800"));
        foreach (string name in new[] { "", "a\0b", "a\nb", "a\tb", "a\uFFFD" })
            Assert.Throws<ArgumentException>(() => TrustedNetworks.Validate(new() { Ssids = [name] }));
        Assert.Throws<ArgumentException>(() => TrustedNetworks.Validate(new() { Enabled = true }));
        Assert.Throws<ArgumentException>(() => TrustedNetworks.Validate(new() { Ssids = ["Home", "Home"] }));
        Assert.Throws<ArgumentException>(() => TrustedNetworks.Validate(new() { Ssids = Enumerable.Range(0, 33).Select(x => "SSID" + x).ToArray() }));
        TrustedNetworks.Validate(new() { Ssids = ["Home", "home"] });
        TrustedNetworks.Validate(new());
    }
    [Fact]
    public void StopAndRestoreAreSingleTransitionsAndDisconnectCancelsIntent()
    {
        var lifecycle = new TrustedNetworkLifecycle();
        Assert.Equal(TrustedNetworkAction.None, lifecycle.Observe(false, true, false, false));
        Assert.Equal(TrustedNetworkAction.Stop, lifecycle.Observe(false, true, true, false));
        Assert.Equal(TrustedNetworkAction.WaitTrusted, lifecycle.Observe(false, true, true, false));
        Assert.Equal(TrustedNetworkAction.Resume, lifecycle.Observe(false, true, false, false));
        lifecycle.Reset(); Assert.False(lifecycle.Waiting);
        Assert.Equal(TrustedNetworkAction.None, lifecycle.Observe(false, true, false, false));
        lifecycle.Observe(false, true, true, true);
        lifecycle.Observe(false, true, false, true); Guid ticket = lifecycle.Ticket;
        Assert.True(lifecycle.Accept(ticket)); Assert.False(lifecycle.Accept(Guid.NewGuid()));
        lifecycle.Reset(); Assert.False(lifecycle.Accept(ticket)); Assert.Equal(Guid.Empty, lifecycle.Ticket);
        Assert.Equal(TrustedNetworkAction.None, lifecycle.Observe(false, true, false, true));
    }
    [Theory]
    [InlineData(true, true, false, TrustedNetworkAction.WaitSleep)]
    [InlineData(false, false, false, TrustedNetworkAction.WaitNetwork)]
    [InlineData(false, true, true, TrustedNetworkAction.WaitTrusted)]
    public void PowerOfflineAndReturnToTrustedInvalidateAnInFlightCheck(bool sleep, bool online, bool trusted, TrustedNetworkAction expected)
    {
        var lifecycle = new TrustedNetworkLifecycle();
        lifecycle.Observe(false, true, true, true);
        Assert.Equal(TrustedNetworkAction.Authorize, lifecycle.Observe(false, true, false, true));
        Guid old = lifecycle.Ticket;
        Assert.Equal(TrustedNetworkAction.Authorize, lifecycle.Observe(false, true, false, true)); Assert.Equal(old, lifecycle.Ticket);
        Assert.Equal(expected, lifecycle.Observe(sleep, online, trusted, true)); Assert.False(lifecycle.Accept(old));
        lifecycle.Observe(false, true, false, true); Assert.NotEqual(old, lifecycle.Ticket);
    }
    [Fact]
    public void RemoteManagementApprovalIsRequiredEvenForAnOrdinaryProfile()
    {
        var lifecycle = new TrustedNetworkLifecycle();
        lifecycle.Observe(false, true, true, false);
        Assert.Equal(TrustedNetworkAction.Authorize, lifecycle.Observe(false, true, false, true));
        Assert.NotEqual(Guid.Empty, lifecycle.Ticket);
        Assert.Equal(TrustedNetworkAction.Resume, lifecycle.Observe(false, true, false, false));
    }
    [Fact]
    public void LocalCopyPreservesPolicyAndConnectionTransferResetsIt()
    {
        var store = new ProfileStore();
        store.Profiles[0].TrustedNetworks = new() { Enabled = true, Ssids = ["Home"] };
        var copied = ProfileEdits.Copy(store, 0, 1);
        Assert.Equal("Home", copied.Profiles[1].TrustedNetworks.Ssids.Single());
        copied.Profiles[1].TrustedNetworks.Ssids[0] = "Other";
        Assert.Equal("Home", store.Profiles[0].TrustedNetworks.Ssids[0]);
        var imported = ProfileEdits.ImportConnection(store, 0, new() { Host = "203.0.113.17", Password = "fixture", Hashes = "fixture_hash" });
        Assert.False(imported.Profiles[0].TrustedNetworks.Enabled);
        Assert.Empty(imported.Profiles[0].TrustedNetworks.Ssids);
    }
    [Fact]
    public void ResumeCannotDowngradeManagedFlagOrReplaceSettingsAndConfirmationIsPerCommand()
    {
        var store = ProfileEdits.ImportConnection(new(), 0, new() { Host = "203.0.113.17", Password = "fixture", Hashes = "fixture_hash" });
        store.Profiles[0].TrustedNetworks = new() { Enabled = true, Ssids = ["Home"] };
        var before = RuntimeSettings.CreateStart(store, 0);
        var after = RuntimeSettings.CreateStart(store, 0);
        after.ConfirmRemoteDisconnect = true; Assert.True(TrustedNetworks.SameStart(before, after));
        after.ManagedProfile = true; Assert.False(TrustedNetworks.SameStart(before, after));
        after.ManagedProfile = false; after.TrustedNetworks.Ssids[0] = "Other"; Assert.False(TrustedNetworks.SameStart(before, after));
        Assert.DoesNotContain("Home", before.ToString()); Assert.DoesNotContain("Home", before.TrustedNetworks.ToString());
        var snapshot = new ServiceSnapshot("trusted_network", 0, 1, "vpn", "Wireless80211", []);
        string report = DiagnosticReport.Build(snapshot, null);
        Assert.Contains("Доверенная", report); Assert.Contains("Системный VPN не активен", report);
        Assert.DoesNotContain("SSID", JsonSerializer.Serialize(snapshot, PipeProtocol.Json));
        Assert.DoesNotContain("Home", report);
    }
}

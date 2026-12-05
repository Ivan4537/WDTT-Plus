using System.Net;
using System.Net.NetworkInformation;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class SharingAddressTests
{
    [Theory]
    [InlineData("169.254.156.202", 16, PrefixOrigin.WellKnown, SuffixOrigin.LinkLayerAddress, true)]
    [InlineData("169.254.156.202", 16, PrefixOrigin.Manual, SuffixOrigin.Manual, false)]
    [InlineData("169.254.156.202", 16, PrefixOrigin.WellKnown, SuffixOrigin.Manual, false)]
    [InlineData("169.254.156.202", 24, PrefixOrigin.WellKnown, SuffixOrigin.LinkLayerAddress, false)]
    [InlineData("192.168.137.1", 24, PrefixOrigin.Manual, SuffixOrigin.Manual, false)]
    public void OnlyWindowsGeneratedLinkLocalAddressesAreExcludedFromStaticConfiguration(
        string address, int prefix, PrefixOrigin origin, SuffixOrigin suffix, bool automatic)
    {
        Assert.Equal(automatic, SharingAddress.IsAutomaticLinkLocal(IPAddress.Parse(address), prefix, origin, suffix));
    }

    [Fact]
    public void DhcpRenewalIsNotMisclassifiedAsAnExternalConfigurationChange()
    {
        var before = new SharingAddress(true, [new("192.168.50.3", 24)], []);
        var pending = new SharingAddress(true, [], []);
        var renewed = new SharingAddress(true, [new("192.168.50.7", 24)], []);
        pending.Validate(); renewed.Validate();
        Assert.True(before.Same(pending)); Assert.True(before.Same(renewed));
        Assert.False(before.Same(renewed with { Dns = ["192.0.2.53"] }));
        Assert.False(before.Same(renewed with { Dhcp = false }));
    }
    [Fact]
    public void StaticAddressAndDnsChangesRemainProtectedFromAutomaticOverwrite()
    {
        var before = new SharingAddress(false, [new("192.168.50.1", 24), new("192.168.50.2", 24)], ["192.0.2.53", "192.0.2.54"]);
        before.Validate();
        Assert.False(before.Same(before with { Addresses = [new("192.168.50.1", 24)] }));
        Assert.False(before.Same(before with { Addresses = [new("192.168.50.1", 16), new("192.168.50.2", 24)] }));
        Assert.False(before.Same(before with { Dns = ["192.0.2.54", "192.0.2.53"] }));
        Assert.True(before.Same(new(false, [new("192.168.50.1", 24), new("192.168.50.2", 24)], ["192.0.2.53", "192.0.2.54"])));
    }
    [Fact]
    public void UnsupportedRestoreDataIsRejectedBeforeAnyNetworkCommand()
    {
        Assert.Throws<IOException>(() => new SharingAddress(false, [], []).Validate());
        Assert.Throws<IOException>(() => new SharingAddress(false, [new("192.168.50.1", 0)], []).Validate());
        Assert.Throws<IOException>(() => new SharingAddress(false, [new("192.168.50.1", 33)], []).Validate());
        Assert.Throws<IOException>(() => new SharingAddress(false, [new("192.168.50.1", 24)], ["2001:db8::53"]).Validate());
        Assert.Throws<IOException>(() => new SharingAddress(true, null!, []).Validate());
    }
}

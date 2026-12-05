using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class SharingChangeTests
{
    private static readonly Guid Tunnel = Guid.NewGuid(), Network = Guid.NewGuid();
    private static readonly SharingObservation Expected = new([new(Tunnel, 0), new(Network, 1)],
        new(false, [new("192.168.137.1", 24)], []));
    private static string? Reason(SharingObservation? current, bool present = true, bool up = true, bool tunnel = true) =>
        SharingChange.Reason(Tunnel, Network, Expected, current, present, up, tunnel, true);

    [Fact]
    public void DistinguishesMissingOrDisconnectedAdapterFromReadFailure()
    {
        Assert.Equal("sharing_adapter_missing", Reason(null, present: false));
        Assert.Equal("sharing_adapter_down", Reason(null, up: false));
        Assert.Equal("sharing_tunnel_missing", Reason(null, tunnel: false));
        Assert.Equal("sharing_check_failed", Reason(null));
        Assert.Null(Reason(Expected));
    }

    [Fact]
    public void ReportsWhichSideOfSharingChangedBeforeCleanupRemovesRoles()
    {
        Assert.Equal("sharing_source_disabled", Reason(Expected with { Roles = [new(Network, 1)] }));
        Assert.Equal("sharing_source_changed", Reason(Expected with { Roles = [new(Guid.NewGuid(), 0), new(Network, 1)] }));
        Assert.Equal("sharing_destination_changed", Reason(Expected with { Roles = [new(Tunnel, 0)] }));
        Assert.Equal("sharing_destination_changed", Reason(Expected with { Roles = [new(Tunnel, 0), new(Guid.NewGuid(), 1)] }));
    }

    [Fact]
    public void SeparatesAddressDnsAndDhcpChangesWithoutExposingActualValues()
    {
        Assert.Equal("sharing_address_changed", Reason(Expected with { Address = Expected.Address with { Addresses = [new("192.168.138.1", 24)] } }));
        Assert.Equal("sharing_address_changed", Reason(Expected with { Address = Expected.Address with { Addresses = [new("192.168.137.1", 25)] } }));
        Assert.Equal("sharing_dns_changed", Reason(Expected with { Address = Expected.Address with { Dns = ["192.0.2.53"] } }));
        Assert.Equal("sharing_address_mode_changed", Reason(Expected with { Address = Expected.Address with { Dhcp = true } }));
    }

    [Fact]
    public void PausedSharingAndDhcpRenewalAreNotNewFailures()
    {
        var paused = Expected with { Roles = [] };
        Assert.Null(SharingChange.Reason(Tunnel, Network, paused, paused, true, true, false, false));
        var dhcp = Expected with { Address = Expected.Address with { Dhcp = true } };
        Assert.Null(SharingChange.Reason(Tunnel, Network, dhcp, dhcp with { Address = dhcp.Address with { Addresses = [new("192.168.137.2", 24)] } }, true, true, true, true));
    }

    [Theory]
    [InlineData("sharing_adapter_missing")] [InlineData("sharing_adapter_down")] [InlineData("sharing_tunnel_missing")]
    [InlineData("sharing_source_disabled")] [InlineData("sharing_source_changed")] [InlineData("sharing_destination_changed")]
    [InlineData("sharing_address_changed")] [InlineData("sharing_address_mode_changed")] [InlineData("sharing_dns_changed")]
    [InlineData("sharing_check_failed")]
    public void ReasonsHaveUserMessagesAndARecoveryDestination(string code)
    {
        Assert.True(VpnSharingPolicy.KnownCode(code));
        Assert.DoesNotContain("Не удалось настроить раздачу VPN в Windows", VpnSharingPolicy.Message(code));
        Assert.Equal("Подключение", ConnectionCorrections.Profile(code, false)!.Section);
    }
}

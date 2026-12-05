using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class SharingTransitionTests
{
    private static readonly Guid Network = Guid.NewGuid(), Tunnel = Guid.NewGuid();
    private static readonly SharingRole[] Roles = [new(Tunnel, 0), new(Network, 1)];
    private static readonly SharingAddress Address = new(false, [new("192.168.137.1", 24)], []);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(1), Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void NewLeaseRequiresTheSelectedAddressAndGuardSubnetInTheFreshSnapshot()
    {
        var binding = new ProxyNetworkBinding(Network.ToString("D"), "Wi-Fi", "172.21.45.1", "172.21.45.0/24");
        var pending = new SharingAddress(true, [new("169.254.156.202", 16)], []);
        var network = new SharingObservation([new(Network, 1)], pending);
        foreach (var addresses in new SharingIp[][] { [], pending.Addresses, [new("172.21.45.2", 24)], [new("172.21.45.1", 28)] })
        {
            var sample = network with { Address = pending with { Addresses = addresses } };
            Assert.Equal("sharing_network_unavailable", Assert.Throws<VpnSharingException>(() => sample.InitialSubnets(Network, binding, false)).Code);
        }
        var ready = network with { Address = pending with { Addresses = [.. pending.Addresses, new("172.21.45.1", 24)] } };
        Assert.Equal(new[] { "172.21.45.0/24" }, ready.InitialSubnets(Network, binding, false));
        Assert.Equal("sharing_downstream_required", Assert.Throws<VpnSharingException>(() => ready.InitialSubnets(Network, binding, true)).Code);
        var foreign = ready with { Roles = [new(Guid.NewGuid(), 1)] };
        Assert.Equal("sharing_windows_other_network", Assert.Throws<VpnSharingException>(() => foreign.InitialSubnets(Network, binding, false)).Code);
        var upstream = ready with { Roles = [new(Network, 0)] };
        Assert.Equal("sharing_downstream_required", Assert.Throws<VpnSharingException>(() => upstream.InitialSubnets(Network, binding, false)).Code);
    }

    [Fact]
    public void Sta_compatibility_never_repeats_ambiguous_or_partially_applied_changes()
    {
        const int subscribers = unchecked((int)0x80040201);
        Assert.True(SharingTransition.CanRetryPublicInSta(subscribers, false, 0, [], [], Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, true, 0, [], [], Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(unchecked((int)0x80070005), false, 0, [], [], Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, false, 1, [], [], Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, false, null, [], [], Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, false, 0, [], Roles, Address, Address));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, false, 0, [], [], Address, Address with { Dns = ["1.1.1.1"] }));
        Assert.False(SharingTransition.CanRetryPublicInSta(subscribers, false, 0, [], [], Address with { Dhcp = true }, Address with { Dhcp = true, Addresses = [new("192.168.138.1", 24)] }));
    }

    [Fact]
    public void ARejectedCallCannotClearTheJournalWhenOnlyTheVpnRoleChanged()
    {
        SharingRole[] original = [new(Network, 1)];
        Assert.False(SharingTransition.UnchangedAfterCall(original, Roles, Address, Address));
        var dhcp = Address with { Dhcp = true };
        Assert.False(SharingTransition.UnchangedAfterCall(original, original, dhcp, dhcp with { Addresses = [] }));
        Assert.True(SharingTransition.UnchangedAfterCall(Roles, Roles.Reverse().ToArray(), Address, Address));
    }

    [Fact]
    public async Task ExistingSharingMustBeDisconnectedBeforeSelectingTheVpn()
    {
        var old = Guid.NewGuid();
        var roles = new List<SharingRole> { new(old, 0), new(Network, 1) };
        var calls = new List<(Guid, int?)>();
        await SharingTransition.SwitchPublicAsync(Tunnel, Network, () => roles.ToArray(), (id, role) =>
        {
            // Windows can reject an implicit handoff after partially applying it.
            if (role == 0 && roles.Any(value => value.Id != id))
                throw new IOException("EVENT_E_ALL_SUBSCRIBERS_FAILED");
            calls.Add((id, role)); roles.RemoveAll(value => value.Id == id);
            if (role.HasValue) roles.Add(new(id, role.Value));
            return Task.CompletedTask;
        });
        Assert.Equal(new (Guid, int?)[] { (Network, null), (old, null), (Tunnel, 0) }, calls);
        // Activating the private role is a separate journalled operation.
        Assert.DoesNotContain(new SharingRole(Network, 1), roles);
        Assert.Contains(new SharingRole(Tunnel, 0), roles);
    }

    [Fact]
    public async Task ARejectedDisableMustNotProceedToEnableTheVpn()
    {
        var old = Guid.NewGuid(); var calls = new List<Guid>();
        await Assert.ThrowsAsync<IOException>(() => SharingTransition.SwitchPublicAsync(Tunnel, Network,
            () => [new(old, 0)], (id, role) =>
            {
                calls.Add(id); throw new IOException("Windows refused the change");
            }));
        Assert.Equal(old, Assert.Single(calls));
    }

    [Fact]
    public async Task AnExistingVpnSourceDoesNotDisableThePrivateNetwork()
    {
        var calls = new List<(Guid, int?)>();
        await SharingTransition.SwitchPublicAsync(Tunnel, Network, () => Roles, (id, role) =>
        { calls.Add((id, role)); return Task.CompletedTask; });
        Assert.Equal((Tunnel, (int?)0), Assert.Single(calls));
    }

    [Fact]
    public async Task APrivateRoleLeftAfterStoppingMustBeDetachedBeforeReconnecting()
    {
        var calls = new List<(Guid, int?)>();
        await SharingTransition.SwitchPublicAsync(Tunnel, Network, () => [new(Network, 1)], (id, role) =>
        { calls.Add((id, role)); return Task.CompletedTask; });
        Assert.Equal(new (Guid, int?)[] { (Network, null), (Tunnel, 0) }, calls);
    }

    [Fact]
    public async Task AnotherPrivateNetworkMustNotBeModifiedDuringHandoff()
    {
        bool changed = false;
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingTransition.SwitchPublicAsync(Tunnel, Network,
            () => [new(Guid.NewGuid(), 1)], (id, role) => { changed = true; return Task.CompletedTask; }));
        Assert.Equal("sharing_windows_other_network", error.Code); Assert.False(changed);
    }

    [Fact]
    public async Task TransientMissingAddressAndAnAddressChangeMustSettleBeforeSuccess()
    {
        int reads = 0;
        var result = await SharingTransition.WaitAsync(Roles, null, () => Roles, () => ++reads switch
        {
            1 => throw new IOException("Pending IP change"),
            2 => Address with { Addresses = [new("192.168.50.1", 24)] },
            _ => Address
        }, Timeout, Interval);
        Assert.True(reads >= 5); Assert.Equal(Address, result.Address);
    }

    [Fact]
    public async Task PrivateActivationWaitsForTheGatewayEvenAfterLinkLocalSettles()
    {
        int reads = 0;
        var pending = new SharingAddress(true, [new("169.254.156.202", 16)], []);
        var gateway = new SharingAddress(false, [new("172.21.45.1", 24)], []);
        var result = await SharingTransition.WaitAsync(Roles, null, () => Roles,
            () => ++reads <= 5 ? pending : gateway, true, Timeout, Interval);
        Assert.True(reads >= 8);
        Assert.Equal(gateway, result.Address);
    }

    [Fact]
    public async Task LinkLocalAloneCannotFinishActivationButCanSettleDuringRestoration()
    {
        var address = new SharingAddress(true, [new("169.254.156.202", 16)], []);
        Assert.Equal(address, (await SharingTransition.WaitAsync(Roles, null, () => Roles,
            () => address, Timeout, Interval)).Address);
        await Assert.ThrowsAsync<IOException>(() => SharingTransition.WaitAsync(Roles, null, () => Roles,
            () => address, true, TimeSpan.FromMilliseconds(60), Interval));
    }

    [Fact]
    public async Task AContinuouslyChangingAddressNeverReportsReady()
    {
        int reads = 0;
        await Assert.ThrowsAsync<IOException>(() => SharingTransition.WaitAsync(Roles, null, () => Roles,
            () => Address with { Addresses = [new(++reads % 2 == 0 ? "192.168.137.1" : "192.168.50.1", 24)] }, TimeSpan.FromMilliseconds(100), Interval));
    }

    [Fact]
    public async Task PublicSwitchCanDetachOnlyItsOwnDownstream()
    {
        var result = await SharingTransition.WaitAsync(Roles, Network, () => [new(Tunnel, 0)], () => Address, Timeout, Interval);
        Assert.Equal(new SharingRole(Tunnel, 0), Assert.Single(result.Roles));
        var foreign = new SharingRole(Guid.NewGuid(), 1);
        var error = await Assert.ThrowsAsync<VpnSharingException>(() => SharingTransition.WaitAsync(Roles, Network,
            () => [new(Tunnel, 0), foreign], () => Address, Timeout, Interval));
        Assert.Equal("sharing_restore_conflict", error.Code);
    }
}

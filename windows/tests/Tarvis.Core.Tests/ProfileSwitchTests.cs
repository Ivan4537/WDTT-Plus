using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProfileSwitchTests
{
    private static readonly Guid Instance = Guid.Parse("12e1c3b9-b873-4015-b8bd-e4731d3bacdb");
    private static ServiceSnapshot Current(string state = "vpn_ready", string mode = "vpn", int? slot = 0, long generation = 7) =>
        new(state, slot, generation, mode, "Ethernet", [], InstanceId: Instance);
    private static RuntimeExpectation Expected() => new(Instance, 7);

    [Theory]
    [InlineData("vpn_ready", "vpn")]
    [InlineData("proxy_ready", "auto")]
    [InlineData("proxy_ready", "socks5")]
    [InlineData("proxy_ready", "http")]
    [InlineData("connecting", "vpn")]
    [InlineData("waiting_network", "vpn")]
    [InlineData("suspended", "vpn")]
    [InlineData("trusted_network", "vpn")]
    [InlineData("trusted_resume_required", "vpn")]
    public void SelectionSwitchesAnExistingConnectionWithoutRestartingTheSameSlot(string state, string mode)
    {
        var value = Current(state, mode);
        Assert.True(ProfileSwitch.ShouldReconnect(value, 1));
        Assert.False(ProfileSwitch.ShouldReconnect(value, 0));
        Assert.True(ProfileSwitch.CanReplace(Expected(), value, hasDesired: true));
    }

    [Theory]
    [InlineData("disconnected")][InlineData("error")][InlineData("vpn_conflict")]
    [InlineData("hash_check_complete")][InlineData("checking_hashes")][InlineData("unknown")]
    public void AnInactiveOrDiagnosticOperationDoesNotStartFromProfileSelection(string state) =>
        Assert.False(ProfileSwitch.ShouldReconnect(Current(state), 1));

    [Fact] public void AClosedCaptchaCannotSilentlyRestartOnSelection() =>
        Assert.False(ProfileSwitch.ShouldReconnect(Current("user_interaction_required", mode: ""), 1));

    [Fact] public void AConnectionAwaitingCaptchaCanBeReplacedButAHashCheckCannot()
    {
        var value = Current("user_interaction_required") with { PendingCaptchas = 1 };
        Assert.True(ProfileSwitch.ShouldReconnect(value, 2));
        value = value with { HashChecks = new[] { new HashCheck(1, "captcha") } };
        Assert.False(ProfileSwitch.ShouldReconnect(value, 2));
        Assert.False(ProfileSwitch.CanReplace(Expected(), value, true));
    }

    [Fact] public void AManualStopDuringPreparationPreventsRestart() =>
        Assert.False(ProfileSwitch.CanReplace(Expected(), Current("disconnected", generation: 8), false));

    [Fact] public void AnotherStartDuringPreparationMustNotBeOverwritten() =>
        Assert.False(ProfileSwitch.CanReplace(Expected(), Current(slot: 2, generation: 9), true));

    [Fact] public void AServiceRestartInvalidatesTheExpectedRuntime() =>
        Assert.False(ProfileSwitch.CanReplace(Expected(), Current() with { InstanceId = Guid.NewGuid() }, true));

    [Fact] public void AReadinessChangeWithinTheSameOperationDoesNotBlockSwitching() =>
        Assert.True(ProfileSwitch.CanReplace(Expected(), Current("connecting"), true));

    [Theory][InlineData("disconnected")][InlineData("error")][InlineData("vpn_conflict")][InlineData("hash_check_complete")]
    public void AManualConnectCanStartInTheExpectedIdleState(string state) =>
        Assert.True(ProfileSwitch.CanReplace(Expected(), Current(state, mode: ""), false));

    [Fact] public void MissingOrInvalidIdentityFailsClosed()
    {
        Assert.False(ProfileSwitch.CanReplace(new(Guid.Empty, 7), Current(), true));
        Assert.False(ProfileSwitch.CanReplace(new(Instance, -1), Current(generation: -1), true));
        Assert.False(ProfileSwitch.ShouldReconnect(null, 1));
        Assert.False(ProfileSwitch.ShouldReconnect(Current(), 3));
        Assert.False(ProfileSwitch.ShouldReconnect(Current(slot: null), 1));
    }

    [Fact] public void AnIncompleteTargetIsAvailableForEditingWithoutReplacingTheConnection()
    {
        var profile = new Profile { Slot = 1 };
        Assert.Contains("адрес", ProfileSwitch.TargetProblem(profile));
        profile.Connection.Host = "vpn.example.org";
        Assert.Contains("пароль", ProfileSwitch.TargetProblem(profile));
        profile.Connection.Password = "test-password";
        Assert.Contains("VK", ProfileSwitch.TargetProblem(profile));
        profile.Connection.Hashes = new string('a', 43);
        Assert.Equal("", ProfileSwitch.TargetProblem(profile));
        profile.Workers = 1;
        Assert.NotEmpty(ProfileSwitch.TargetProblem(profile));
    }
}

using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class HotspotFailureTests
{
    [Theory]
    [InlineData("DisabledByHardwareLimitation", "sharing_hotspot_hardware")]
    [InlineData("DisabledByGroupPolicy", "sharing_hotspot_policy")]
    [InlineData("Enabled", "")]
    [InlineData("DisabledDueToUnknownCause", "")]
    [InlineData("DisabledBySystemCapability", "")]
    public void UsesOnlyExplicitWindowsReasons(string capability, string code) =>
        Assert.Equal(code, HotspotFailure.CapabilityCode(capability));

    [Fact]
    public void MissingHardwareRequiresTwoSuccessfulConsistentObservations()
    {
        foreach (var first in Enum.GetValues<WifiAvailability>())
        foreach (var second in Enum.GetValues<WifiAvailability>())
        {
            string expected = first == WifiAvailability.Unavailable && second == WifiAvailability.Unavailable ? "sharing_wifi_unavailable" :
                first == WifiAvailability.ServiceStopped && second == WifiAvailability.ServiceStopped ? "sharing_wifi_service_stopped" : "sharing_mobile_failed";
            Assert.Equal(expected, HotspotFailure.Refine("sharing_mobile_failed", first, second));
        }
    }

    [Theory]
    [InlineData("sharing_hotspot_policy")]
    [InlineData("sharing_wifi_off")]
    [InlineData("sharing_mobile_route")]
    [InlineData("sharing_subnet_conflict")]
    [InlineData("sharing_tunnel_missing")]
    public void PreservesKnownCauseEvenWhenWifiIsUnavailable(string code)
    {
        Assert.False(HotspotFailure.MayRefine(code));
        Assert.Equal(code, HotspotFailure.Refine(code, WifiAvailability.Unavailable, WifiAvailability.Unavailable));
    }

    [Fact]
    public void HardwareCapabilityDoesNotDistinguishAbsenceFromUnsupportedDriver()
    {
        const string hardware = "sharing_hotspot_hardware";
        Assert.Equal(hardware, HotspotFailure.Refine(hardware, WifiAvailability.Unknown, WifiAvailability.Unknown));
        Assert.Equal(hardware, HotspotFailure.Refine(hardware, WifiAvailability.Available, WifiAvailability.Available));
        Assert.Equal("sharing_wifi_unavailable", HotspotFailure.Refine(hardware, WifiAvailability.Unavailable, WifiAvailability.Unavailable));
        Assert.Equal("sharing_wifi_off", HotspotFailure.OperationCode("WiFiDeviceOff"));
        Assert.Equal("", HotspotFailure.OperationCode("Unknown"));
    }

    [Theory]
    [InlineData("sharing_wifi_unavailable")]
    [InlineData("sharing_wifi_off")]
    [InlineData("sharing_wifi_service_stopped")]
    [InlineData("sharing_hotspot_hardware")]
    [InlineData("sharing_hotspot_policy")]
    public void PresentsSpecificReasonAndAWorkingWindowsSettingsAction(string code)
    {
        Assert.True(VpnSharingPolicy.KnownCode(code));
        Assert.NotEqual(VpnSharingPolicy.Message("sharing_mobile_failed"), VpnSharingPolicy.Message(code));
        var action = ConnectionCorrections.Profile(code, false);
        Assert.Contains(action!.Section, new[] { "windows_hotspot", "windows_connections" });
    }
}

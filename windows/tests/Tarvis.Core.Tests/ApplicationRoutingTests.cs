using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ApplicationRoutingTests
{
    [Fact]
    public void ExistingProfileDefaultsToNoApplicationRules()
    {
        var options = JsonSerializer.Deserialize<RoutingOptions>("{\"Mode\":\"all\"}")!;
        Assert.Equal("all", options.Applications.Mode); Assert.Empty(options.Applications.Paths);
        RoutingRules.Validate(options);
    }
    [Theory]
    [InlineData("exclude")]
    [InlineData("include")]
    public void CombinesAddressRulesWithBoundedAbsoluteExecutables(string mode)
    {
        var options = new RoutingOptions { Applications = new() { Mode = mode, Paths = [@"C:\Program Files\Test\Client.exe"] } };
        RoutingRules.Validate(options);
        options.Mode = "exclude"; options.Rules = ["192.168.0.0/16"];
        RoutingRules.Validate(options);
        foreach (string path in new[] { @"Client.exe", @"C:\..\Client.exe", @"C:\Test\Client.exe:stream", @"\\host\Client.exe", @"C:\Test\*.exe" })
            Assert.Throws<ArgumentException>(() => RoutingRules.ValidateApplications(new() { Mode = mode, Paths = [path] }));
    }
    [Fact]
    public void OldNativeRuntimeCannotSilentlyIgnoreApplicationRules()
    {
        string old = $"WDTT_RUNTIME_V1|{RuntimeContract.Version}|windows-amd64|startup=1|proxy=1|vpn=1|routing=1|captcha=1";
        Assert.True(RuntimeContract.IsCompatible(old, true, true));
        Assert.False(RuntimeContract.IsCompatible(old, true, true, true));
        Assert.True(RuntimeContract.IsCompatible(old + "|apps=1", true, true, true));
        Assert.True(RuntimeContract.IsCompatible(old + "|apps=2", true, true, true));
        Assert.False(RuntimeContract.IsCompatible(old + "|apps=1", true, true, true, true));
        Assert.True(RuntimeContract.IsCompatible(old + "|apps=2", true, true, true, true));
        Assert.False(RuntimeContract.IsCompatible(old + "|apps=3", true, true, true));
    }
}

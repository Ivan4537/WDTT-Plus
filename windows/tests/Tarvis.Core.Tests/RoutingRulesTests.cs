using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RoutingRulesTests
{
    [Theory]
    [InlineData("192.0.2.0/24,10.8.0.0/24,EXAMPLE.com")]
    [InlineData("192.0.2.0/24, 10.8.0.0/24, example.com")]
    [InlineData("192.0.2.0/24\r\n10.8.0.0/24\nexample.com")]
    [InlineData("\n192.0.2.0/24,\r\n 10.8.0.0/24, example.com,EXAMPLE.COM,\n")]
    public void CommasNewlinesAndMixedInputHaveTheSameRules(string input)
    {
        var rules = RoutingRules.ParseInput(input);
        Assert.Equal(["192.0.2.0/24", "10.8.0.0/24", "example.com"], rules);
        RoutingRules.Validate(new() { Mode = "exclude", Rules = rules });
    }
    [Theory]
    [InlineData("192.0.2.1, https://example.com\n10.8.0.0/24")]
    [InlineData("192.0.2.1;10.8.0.0/24")]
    [InlineData("192.0.2.1 10.8.0.0/24")]
    [InlineData("192.0.2.1,*.example.com")]
    public void InvalidRecordIsRejectedInsteadOfSilentlyDropped(string input) =>
        Assert.Throws<ArgumentException>(() => RoutingRules.ParseInput(input));
    [Fact] public void InactiveDraftSurvivesAndMustBeValidBeforeActivation()
    {
        var rules = RoutingRules.ParseInput("192.0.2.1, unfinished\nEXAMPLE.COM", normalize: false);
        Assert.Equal(["192.0.2.1", "unfinished", "EXAMPLE.COM"], rules);
        RoutingRules.Validate(new() { Mode = "all", Rules = rules });
        Assert.Throws<ArgumentException>(() => RoutingRules.Validate(new() { Mode = "include", Rules = rules }));
    }
    [Theory] [InlineData("192.0.2.1")] [InlineData("192.0.2.55/24")] [InlineData("192.0.2.1-192.0.2.6")] [InlineData("example.com")]
    public void AcceptsSupportedRules(string value) => RoutingRules.Validate(new() { Mode = "include", Rules = [value] });
    [Theory] [InlineData("1.2.3")] [InlineData("192.168.01.1")] [InlineData("192.0.2.1/33")] [InlineData("192.0.2.9-192.0.2.1")] [InlineData("*.example.com")] [InlineData("https://example.com")] [InlineData("example..com")] [InlineData("::1")]
    public void RejectsUnsupportedOrAmbiguousRules(string value) => Assert.Throws<ArgumentException>(() => RoutingRules.Validate(new() { Mode = "exclude", Rules = [value] }));
    [Fact] public void RoutingSurvivesProfileCopyButDoesNotEnterConnectionExport()
    {
        var store = new ProfileStore(); store.Profiles[0].Connection = new() { Host = "example.com", Password = "synthetic", Hashes = "synthetic-hash" };
        store.Profiles[0].Routing = new() { Mode = "exclude", Rules = ["192.0.2.0/24"], Dns = "1.1.1.1" };
        var copied = ProfileEdits.Copy(store, 0, 1); Assert.Equal("exclude", copied.Profiles[1].Routing.Mode);
        Assert.DoesNotContain("192.0.2", ProfileEdits.ExportConnection(copied, 1));
        var start = RuntimeSettings.CreateStart(copied, 1); Assert.Equal("1.1.1.1", start.Routing.Dns);
    }
    [Fact] public void OlderRuntimeCannotSilentlyIgnoreSplitRules()
    {
        Assert.False(RuntimeContract.IsCompatible($"WDTT_RUNTIME_V1|{RuntimeContract.Version}|windows-amd64|startup=1|proxy=1|vpn=1", true, true));
        Assert.True(RuntimeContract.IsCompatible($"WDTT_RUNTIME_V1|{RuntimeContract.Version}|windows-amd64|startup=1|proxy=1|vpn=1|routing=1|captcha=1", true, true));
    }
}

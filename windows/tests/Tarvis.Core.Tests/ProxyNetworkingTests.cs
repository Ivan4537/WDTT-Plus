using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProxyNetworkingTests
{
    private static readonly string Network = Guid.NewGuid().ToString("D");
    private static readonly ProxyNetworkBinding Binding = new(Network, "Fixture LAN", "192.168.42.10", "192.168.42.0/24");
    private static StartRequest Start(string mode, string access) => new()
    {
        Slot = 0, Mode = mode, DeviceId = Guid.NewGuid().ToString("D"), Connection = new() { Host = "example.invalid", Password = "fixture-password", Hashes = "fixture-hash" },
        Options = new() { ProxyAccess = access, ProxyInterface = Network, ProxyAuthentication = true, ProxyUsername = "fixture", ProxyPassword = "fixture-secret-password" }
    };

    [Theory]
    [InlineData("auto", "device", "127.0.0.1:1080")]
    [InlineData("auto", "lan", "192.168.42.10:1080")]
    [InlineData("auto", "both", "127.0.0.1:1080,192.168.42.10:1080")]
    [InlineData("socks5", "device", "127.0.0.1:1080")]
    [InlineData("socks5", "lan", "192.168.42.10:1080")]
    [InlineData("socks5", "both", "127.0.0.1:1080,192.168.42.10:1080")]
    [InlineData("http", "device", "127.0.0.1:1080")]
    [InlineData("http", "lan", "192.168.42.10:1080")]
    [InlineData("http", "both", "127.0.0.1:1080,192.168.42.10:1080")]
    public void Every_protocol_and_access_combination_uses_exact_listeners(string mode, string access, string addresses)
    {
        var start = Start(mode, access);
        var args = TransportStart.Arguments(start, 12, 0, "192.0.2.53", proxyNetwork: Binding).ToList();
        Assert.Equal(addresses.Split(',')[0], args[args.IndexOf("-proxy-listen") + 1]);
        Assert.Equal(access == "both" ? Binding.Address + ":1080" : "", args[args.IndexOf("-proxy-extra-listen") + 1]);
        Assert.Equal(access == "device" ? "" : Binding.AllowedCidr, args[args.IndexOf("-proxy-allow-cidr") + 1]);
        string ready = $"PROXY_READY|{mode}|{addresses}|udp=true|auth=true";
        Assert.Equal("proxy_ready", RuntimeEvents.Parse(ready, start, false, Binding)?.Kind);
        if (access != "device") Assert.Null(RuntimeEvents.Parse(ready.Replace("192.168.42.10", "192.168.42.11"), start, false, Binding));
        var state = new ServiceSnapshot("proxy_ready", 0, 3, mode, "Ethernet", [], ProxyPort: 1080, ProxyAuthentication: true, InstanceId: Guid.NewGuid(), ProxyAccess: access, ProxyLanAddress: access == "device" ? "" : Binding.Address);
        var sharing = new ProxySharing(); sharing.RememberDetails(new(state.InstanceId, state.Generation, "fixture", "fixture-secret-password"), state);
        var options = sharing.Current(state)!.Options;
        Assert.Equal((mode == "auto" ? 2 : 1) * addresses.Split(',').Length, options.Count);
        Assert.All(options, option =>
        {
            Assert.NotEmpty(ProxySharing.CodeSvg(option));
            if (option.Protocol == "socks5") Assert.NotEmpty(ProxySharing.CodeSvg(option, telegram: true));
        });
    }

    [Theory]
    [InlineData("0.0.0.0")] [InlineData("8.8.8.8")] [InlineData("127.0.0.2")] [InlineData("::1")] [InlineData("192.168.1.1.invalid")]
    public void Wildcard_public_loopback_and_hostname_cannot_become_a_LAN_binding(string host)
    {
        Assert.False(ProxyNetworking.PrivateAddress(host));
        Assert.Throws<ProxyNetworkUnavailableException>(() => ProxyNetworking.ListenAddresses("lan", 1080, Binding with { Address = host }));
    }

    [Theory]
    [InlineData("10.12.3.4", 8, "10.12.3.0/24")]
    [InlineData("172.19.42.20", 16, "172.19.42.0/24")]
    [InlineData("192.168.137.1", 24, "192.168.137.0/24")]
    [InlineData("192.168.137.5", 30, "192.168.137.4/30")]
    public void Peer_network_never_widens_beyond_the_selected_subnet_or_24(string address, int prefix, string expected) =>
        Assert.Equal(expected, ProxyNetworking.RestrictedCidr(address, prefix));

    [Fact]
    public void LAN_requires_authentication_and_missing_network_never_falls_back_to_wildcard()
    {
        var start = Start("auto", "both"); start.Options.ProxyAuthentication = false;
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(start));
        start.Options.ProxyAuthentication = true; start.Options.ProxyPassword = "short";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(start));
        start.Options.ProxyPassword = "fixture-secret-password"; start.Options.ProxyInterface = "";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(start));
        Assert.Throws<ProxyNetworkUnavailableException>(() => ProxyNetworking.ListenAddresses("both", 1080, null));
        Assert.Throws<ProxyNetworkUnavailableException>(() => ProxyNetworking.ListenAddresses("both", 1080, Binding with { AllowedCidr = "192.168.0.0/16" }));
    }

    [Fact]
    public void LAN_requires_an_explicit_native_capability_before_credentials_are_released()
    {
        string old = $"WDTT_RUNTIME_V1|{RuntimeContract.Version}|windows|startup=1|proxy=1|vpn=1|routing=1|captcha=1|apps=2";
        Assert.True(RuntimeContract.IsCompatible(old));
        Assert.False(RuntimeContract.IsCompatible(old, requireProxyLan: true));
        Assert.True(RuntimeContract.IsCompatible(old + "|lan=1", requireProxyLan: true));
        Assert.False(RuntimeContract.IsCompatible(old + "|lan=0", requireProxyLan: true));
    }
}

using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProxySharingTests
{
    [Fact]
    public void Profile_name_is_carried_as_a_standard_fragment_without_affecting_telegram_parameters()
    {
        var state = new ProxySharing().Current(Ready(), "Чехия # 1 & Wi-Fi")!;
        foreach (var option in state.Options)
        {
            Assert.Equal(option.Name, Uri.UnescapeDataString(new Uri(option.Link).Fragment.TrimStart('#')));
            Assert.Contains("Чехия # 1 & Wi-Fi", option.Name);
            Assert.NotEmpty(ProxySharing.CodeSvg(option));
        }
        var socks = state.Options[0];
        Assert.DoesNotContain("name=", socks.TelegramLink);
        Assert.NotEmpty(ProxySharing.CodeSvg(socks, telegram: true));
        Assert.Throws<ArgumentException>(() => ProxySharing.CodeSvg(socks with { Link = socks.Link + "tampered" }));
    }
    private static readonly Guid Instance = Guid.NewGuid();
    private static ServiceSnapshot Ready(string mode = "auto", long generation = 2, bool authentication = false) =>
        new("proxy_ready", 1, generation, mode, "Ethernet", [], ProxyPort: 1080, ProxyAuthentication: authentication, InstanceId: Instance);

    [Theory]
    [InlineData("auto", 2)] [InlineData("socks5", 1)] [InlineData("http", 1)]
    public void Only_running_proxy_protocols_are_offered(string mode, int count)
    {
        var sharing = new ProxySharing(); var state = sharing.Current(Ready(mode))!;
        Assert.Equal(count, state.Options.Count);
        Assert.All(state.Options, option => Assert.Equal("127.0.0.1", new Uri(option.Link).Host));
        Assert.Null(sharing.Current(Ready() with { State = "vpn_ready", Mode = "vpn" }));
        Assert.Null(sharing.Current(Ready() with { State = "disconnected" }));
        Assert.Null(sharing.Current(Ready() with { ProxyPort = 0 }));
    }

    [Fact]
    public void Links_escape_credentials_and_never_follow_edited_profile_fields()
    {
        var sharing = new ProxySharing(); var current = Ready(authentication: true);
        var options = new RuntimeOptions { ProxyAuthentication = true, ProxyUsername = "юзер@a", ProxyPassword = "p:# /?&%" };
        var start = new StartRequest { Slot = 1, Mode = "auto", ProxyPort = 1080, Options = options };
        sharing.Remember(new() { Operation = "connect_if_current", Start = start }, new(PipeProtocol.Version, Guid.NewGuid(), true, "ok", current));
        options.ProxyPassword = "changed-after-start";
        var state = sharing.Current(current)!;
        Assert.True(state.CredentialsIncluded);
        var socks = state.Options[0];
        Assert.Equal("socks5", socks.Protocol);
        Assert.Contains(Uri.EscapeDataString("p:# /?&%"), socks.Link);
        Assert.Contains("&pass=" + Uri.EscapeDataString("p:# /?&%"), socks.TelegramLink);
        Assert.DoesNotContain("changed-after-start", socks.Link);
        Assert.DoesNotContain("p:", socks.ToString());
        Assert.NotEmpty(ProxySharing.CodeSvg(socks));
        Assert.NotEmpty(ProxySharing.CodeSvg(socks, telegram: true));
        Assert.Null(sharing.Current(null));
        Assert.True(sharing.Current(current)!.CredentialsIncluded);
        Assert.False(sharing.Current(current with { Generation = 3 })!.CredentialsIncluded);
    }

    [Fact]
    public void Restarted_or_external_sessions_never_reuse_another_sessions_password()
    {
        var sharing = new ProxySharing(); var state = sharing.Current(Ready(authentication: true))!;
        Assert.False(state.CredentialsIncluded); Assert.True(state.Authentication);
        Assert.All(state.Options, option => Assert.Empty(new Uri(option.Link).UserInfo));
        Assert.DoesNotContain("pass=", state.Options[0].TelegramLink);
        Assert.Empty(state.Options[1].TelegramLink);
        Assert.Throws<ArgumentException>(() => ProxySharing.CodeSvg(state.Options[0] with { Link = "https://example.invalid/" }));
        Assert.Throws<ArgumentException>(() => ProxySharing.CodeSvg(state.Options[0] with { Link = "socks5://192.0.2.1:1080" }));
    }

    [Theory]
    [InlineData("RUNTIME_ERROR_V1|server_dns", "network", "DNS")]
    [InlineData("RUNTIME_ERROR_V1|proxy_port", "", "занят")]
    [InlineData("RUNTIME_ERROR_V1|server_address", "", "адрес")]
    public void Failure_reasons_remain_specific(string line, string value, string text)
    {
        var item = RuntimeEvents.Parse(line, new StartRequest(), false)!;
        Assert.Equal("error", item.Kind); Assert.Equal(value, item.Value); Assert.Contains(text, item.Message);
        Assert.Null(RuntimeEvents.Parse(line + "|unexpected-secret", new StartRequest(), false));
    }

    [Theory]
    [InlineData("auto", true)] [InlineData("socks5", true)] [InlineData("http", true)] [InlineData("vpn", false)]
    public void Other_vpn_is_context_after_proxy_failure_and_not_a_diagnosis(string mode, bool context)
    {
        const string reason = "Процесс подключения завершился.";
        Assert.Equal(reason, TransportFailure.Describe(reason, mode, false));
        Assert.Equal(context, TransportFailure.Describe(reason, mode, true).Contains("другой VPN"));
        Assert.StartsWith(reason, TransportFailure.Describe(reason, mode, true));
    }
}

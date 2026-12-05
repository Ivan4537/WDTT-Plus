using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionCorrectionsTests
{
    [Theory]
    [InlineData("profile_host", "Параметры профиля", "host")]
    [InlineData("profile_password", "Параметры профиля", "password")]
    [InlineData("profile_workers", "Параметры профиля", "workers")]
    [InlineData("profile_dns", "Правила VPN", "routingDns")]
    [InlineData("profile_rules", "Правила VPN", "routingRules")]
    [InlineData("server_access", "SSH-доступ", "")]
    public void KnownValidationIssuesHaveSpecificDestinations(string code, string page, string field)
    {
        var hint = ConnectionCorrections.Profile(code, false)!;
        Assert.Equal(page, hint.Section); Assert.Equal(field, hint.Field);
    }
    [Fact]
    public void HashCorrectionFollowsProfileTypeAndUnknownErrorsAreNotGuessed()
    {
        Assert.Equal("Доступ и хеши", ConnectionCorrections.Profile("profile_hashes", true)!.Section);
        Assert.Equal("Параметры профиля", ConnectionCorrections.Profile("profile_hashes", false)!.Section);
        var state = new ServiceSnapshot("error", 0, 1, "vpn", "Ethernet", [new(1, "error", "Timeout password DNS", 1)]);
        Assert.Equal("Журнал", ConnectionCorrections.Runtime("unknown", state, null, false).Section);
        Assert.Equal("captcha", ConnectionCorrections.Runtime("unknown", state with { PendingCaptchas = 1 }, null, false).Section);
        Assert.Equal("Доступ и хеши", ConnectionCorrections.Runtime("unknown", state with { HashChecks = [new(0, "dead")] }, null, true).Section);
    }
    [Fact]
    public void DnsAndRuleValidationProduceDistinctCodes()
    {
        var profile = new Profile { Routing = new() { Dns = "https://example.org/dns" } };
        Assert.Equal("profile_dns", Assert.Throws<ProfileEditException>(() => ProfileEdits.ValidateDraft(profile)).Code);
        profile.Routing = new() { Mode = "include", Rules = ["*.example.org"] };
        Assert.Equal("profile_rules", Assert.Throws<ProfileEditException>(() => ProfileEdits.ValidateDraft(profile)).Code);
    }

    [Theory]
    [InlineData("sharing_hotspot_running", "windows_hotspot")]
    [InlineData("sharing_hotspot_busy", "windows_hotspot")]
    [InlineData("sharing_windows_in_use", "windows_connections")]
    [InlineData("sharing_state_unconfirmed", "Подключение")]
    public void SharingRecoveryActionSurvivesSuccessfulStatusPollingAndCleanup(string code, string destination)
    {
        var state = new ServiceSnapshot("error", 0, 4, "vpn", "Ethernet",
            [new(1, "warning", "Fixture", 1) { Code = code }, new(2, "info", "Транспорт завершён", 1)]);
        Assert.Equal(destination, ConnectionCorrections.Runtime("ok", state, null, false).Section);
        Assert.Equal(destination, ConnectionCorrections.Runtime("error", state, null, false).Section);
        Assert.Equal(destination, ConnectionCorrections.Runtime(code, state, null, false).Section);
        Assert.Equal("Журнал", ConnectionCorrections.Runtime("ok", state with
        { Logs = [.. state.Logs, new(3, "error", "Another failure", 1)] }, null, false).Section);
    }
}

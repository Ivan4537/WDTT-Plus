namespace Tarvis.Core.Tests;

public sealed class LocalServiceAccessTests
{
    [Theory]
    [InlineData("service_other_user")]
    [InlineData("service_access_denied")]
    [InlineData("service_untrusted")]
    public void AccessFailuresHaveSpecificDiagnostics(string code)
    {
        Assert.True(LocalServiceAccess.KnownCode(code));
        Assert.True(FailureDiagnostics.KnownCode(code));
        Assert.Equal(LocalServiceAccess.Message(code), StatusText.Error(code));
        Assert.Equal(LocalServiceAccess.Message(code), new LocalServiceAccessException(code).Message);
    }

    [Fact]
    public void TrayExplainsAccountRestrictionAndCannotManageTheOtherUser()
    {
        var model = TrayPresentation.Create(new(), null, false, true, false, false, false, serviceAccessCode: "service_other_user");
        Assert.Equal(LocalServiceAccess.Title("service_other_user"), model.State);
        Assert.False(model.Connection.Enabled);
        Assert.Contains(LocalServiceAccess.Message("service_other_user"), model.Connection.Help);
    }

    [Fact]
    public void MissingServiceSnapshotDoesNotProveThatTheMachineVpnStopped()
    {
        string report = DiagnosticReport.Build(null, null);
        Assert.Contains("Состояние системного VPN недоступно", report);
        Assert.DoesNotContain("Системный VPN не активен", report);
        Assert.Contains("Раздача VPN: состояние недоступно", report);
    }
}

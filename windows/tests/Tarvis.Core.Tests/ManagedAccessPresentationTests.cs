using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ManagedAccessPresentationTests
{
    [Fact]
    public void SeparateDetailsAndDisplayColorNeverChangeTheAccessDecision()
    {
        var status = RemoteDocuments.ParseStatus("""
            {"version":1,"allow_connect":false,"severity":"warning","title":"Требуется действие",
             "message":"Откройте страницу сервиса.","detail":{"label":"Доступно до","value":"10.11.2026 14:45"},
             "action":{"available":true,"label":"Открыть"}}
            """);
        var view = ManagedAccessPresentation.Create(new(), status);
        Assert.False(status.AllowConnect);
        Assert.Equal("warning", view.Severity);
        Assert.Equal("Доступно до", view.DetailLabel);
        Assert.Equal("10.11.2026 14:45", view.DetailValue);
        Assert.Equal("Доступно до: 10.11.2026 14:45", view.Detail);
        Assert.DoesNotContain("Открыть", view.ToString());
    }

    [Theory]
    [InlineData(true, "Доступ разрешён", "normal")]
    [InlineData(false, "Подключение недоступно", "error")]
    public void OlderServicesWithoutPresentationHaveUsefulFallbacks(bool allowed, string title, string severity)
    {
        var view = ManagedAccessPresentation.Create(new(), new() { AllowConnect = allowed, Detail = "Сведения сервиса" });
        Assert.Equal(title, view.Title); Assert.Equal(severity, view.Severity);
        Assert.Equal("Сведения сервиса", view.Detail);
    }

    [Fact]
    public void PresentationRedactsSecretsAndOmitsExactDuplicateParagraphs()
    {
        var profile = new Profile { Connection = new() { Password = "fixture-secret-abcdef" } };
        var view = ManagedAccessPresentation.Create(profile, new() { Title = "Одинаковый текст", Message = "Одинаковый текст",
            DetailLabel = "Сведения", DetailValue = "fixture-secret-abcdef\n\nДополнение" });
        Assert.Empty(view.Message);
        Assert.DoesNotContain(profile.Connection.Password, view.DetailValue);
        Assert.Contains("\n\nДополнение", view.DetailValue);
    }
}

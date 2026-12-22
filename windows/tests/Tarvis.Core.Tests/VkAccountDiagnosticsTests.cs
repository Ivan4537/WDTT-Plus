using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VkAccountDiagnosticsTests
{
    [Fact]
    public void ReportContainsModeAndRecoveryStateWithoutAccountSecrets()
    {
        var view = new VkAccountView(12345, "private-user-name", "private-avatar", "SDK_1107", "API_REFRESH_REQUIRED", 1234567890,
            ["private-hash"], true, true);
        var facts = VkAccountDiagnostics.Facts(new Profile { VkAuthorized = true, VkAccountId = "private-scope" }, view);
        string report = SupportDiagnostics.Build(facts, "", "", []);
        Assert.Contains("С аккаунтом", report); Assert.Contains("SDK_1107", report); Assert.Contains("API_REFRESH_REQUIRED", report);
        Assert.Contains("Неизвестен результат создания: да", report);
        foreach (string secret in new[] { "private-user-name", "private-avatar", "private-hash", "private-scope", "12345" }) Assert.DoesNotContain(secret, report);
        Assert.Contains("другой код", string.Join(';', VkAccountDiagnostics.Facts(new Profile(), view with { Status = "private-error" }).Select(x => x.Value)));
        string recovery = SupportDiagnostics.Build(VkAccountDiagnostics.Facts(new Profile(), view with { RecoveryWaiting = 2, SessionRecoveredAt = 123456789 }), "", "", []);
        Assert.Contains("Сессий ожидают автоматического восстановления: 2", recovery);
        Assert.Contains("Автоматическое восстановление выполнялось: да", recovery);
    }
    [Fact]
    public void UnloadedAccountIsReportedAsUnknownWithoutCreatingRuntime()
    {
        string report = SupportDiagnostics.Build(VkAccountDiagnostics.Facts(new Profile(), null), "", "", []);
        Assert.Contains("Анонимно", report); Assert.Contains("не загружалось", report);
        var state = new ServiceSnapshot("user_interaction_required", 0, 3, "", "Ethernet",
            [new(1, "warning", "private-secret", 1, 0) { Code = "vk_account_ANON_BLOCKED" }]);
        string diagnostic = DiagnosticReport.Build(state, null);
        Assert.Contains("Код ВК: ANON_BLOCKED", diagnostic); Assert.Contains("С аккаунтом", diagnostic); Assert.DoesNotContain("private-secret", diagnostic);
    }

    [Fact]
    public void ChangedProfileSettingDoesNotRewriteTheModeOfTheLastOperation()
    {
        var state = new ServiceSnapshot("error", 1, 3, "", "Ethernet", [], VkAuthorized: true);
        var facts = VkAccountDiagnostics.Facts(new Profile { VkAuthorized = false }, null)
            .Concat(VkAccountDiagnostics.OperationFacts(state)).ToArray();
        Assert.Contains(facts, x => x.Section == "Звонки ВК" && x.Label == "Выбранный режим" && x.Value == "Анонимно");
        Assert.Contains(facts, x => x.Section == "Последняя операция транспорта" && x.Label == "Режим ВК при запуске" && x.Value == "С аккаунтом");
        Assert.Contains(facts, x => x.Section == "Последняя операция транспорта" && x.Label == "Профиль" && x.Value == "2");
        Assert.Empty(VkAccountDiagnostics.OperationFacts(null));
        Assert.Empty(VkAccountDiagnostics.OperationFacts(state with { Slot = null }));
    }

    [Fact]
    public void JournalDescribesEffectiveModeEvenWhenOldFastCallSettingIsEnabled()
    {
        string authorized = VkAccountDiagnostics.StartSummary(true, true, false);
        Assert.Contains("С аккаунтом", authorized);
        Assert.Contains("быстрые звонки: не используются", authorized);
        Assert.DoesNotContain("включены", authorized);
        Assert.Contains("Анонимно", VkAccountDiagnostics.StartSummary(false, true, false));
        Assert.Contains("включены настройкой", VkAccountDiagnostics.StartSummary(false, true, false));
        Assert.Contains("действие: проверка хешей", VkAccountDiagnostics.StartSummary(true, false, true));
    }
}

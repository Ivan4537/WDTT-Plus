using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VkConnectionIssueTests
{
    private static ServiceSnapshot Failed(string code, string state = "user_interaction_required") => new(state, 1, 7, "vpn", "Ethernet",
        [new(1, "warning", "private provider text must not be used", 1, 1) { Code = "vk_account_" + code }]);

    [Theory]
    [InlineData("ANON_BLOCKED", "анонимное")]
    [InlineData("API_REFRESH_REQUIRED", "свежий доступ")]
    [InlineData("ACCOUNT_RESTRICTED", "ограничил аккаунт")]
    [InlineData("CAPTCHA_REQUIRED", "проверку")]
    [InlineData("SESSION_RENEW_REQUIRED", "повторное подключение")]
    [InlineData("SESSION_RECOVERY_WAIT", "автоматически")]
    [InlineData("SDK_104", "подпись")]
    [InlineData("NETWORK_DNS", "DNS")]
    [InlineData("SDK_1107", "1107")]
    [InlineData("CALL_UNAVAILABLE", "присоединиться")]
    [InlineData("VK_7", "это действие")]
    [InlineData("VK_15", "это действие")]
    [InlineData("VK_1051", "это действие")]
    [InlineData("CALL_FULL", "нет свободных мест")]
    public void HeaderLogAndActionUseSameBoundedCause(string code, string expected)
    {
        var state = Failed(code);
        var parsed = RuntimeEvents.Parse("VK_ACCOUNT_V1|" + code, new StartRequest(), false)!;
        Assert.Equal("vk_issue", parsed.Kind);
        Assert.Contains(expected, parsed.Message);
        Assert.Equal(parsed.Message, ConnectionPresentation.Summary(state));
        var notices = new ConnectionNoticeState();
        var notice = notices.Update(state)!;
        Assert.Equal(parsed.Message, notice.Text);
        Assert.Equal("vk_account_" + code, notice.Code);
        Assert.DoesNotContain("private", notice.Text);
        foreach (bool managed in new[] { false, true })
        {
            var action = ConnectionCorrections.Runtime(notice.Code, state, null, managed);
            Assert.Equal("vkMode", action.Field); Assert.Equal("Параметры профиля", action.Section);
        }
        Assert.Null(notices.Update(state));
        Assert.Equal(parsed.Message, ConnectionPresentation.Failure(state with { State = "error" }));
    }

    [Fact]
    public void RecoveredNewAttemptAndOtherProfileDoNotInheritVkError()
    {
        var failed = Failed("ANON_BLOCKED"); var notices = new ConnectionNoticeState();
        Assert.Contains("С аккаунтом", notices.Update(failed)!.Text);
        Assert.Empty(notices.Update(failed with { State = "vpn_ready", Generation = 8 })!.Text);
        Assert.DoesNotContain("анонимное", ConnectionPresentation.Summary(failed with { State = "connecting", Generation = 8 }));
        Assert.Empty(VkConnectionIssue.FromSnapshot(failed with { Slot = 0 }));
        Assert.Empty(VkConnectionIssue.FromSnapshot(failed with { PendingCaptchas = 1 }));
        Assert.Empty(VkConnectionIssue.FromSnapshot(Failed("UNRECOGNIZED_SECRET")));
        Assert.Null(RuntimeEvents.Parse("VK_ACCOUNT_V1|ANON_BLOCKED|secret", new StartRequest(), false));
    }

    [Fact]
    public void ChangedVkCauseInSameRuntimeUpdatesNoticeAndExplicitCodeSurvivesOlderSnapshot()
    {
        var notices = new ConnectionNoticeState();
        notices.Update(Failed("API_REFRESH_REQUIRED"));
        var changed = notices.Update(Failed("ACCOUNT_RESTRICTED"))!;
        Assert.Contains("ограничил", changed.Text);
        Assert.Equal("vkMode", ConnectionCorrections.Runtime(changed.Code, Failed("UNKNOWN"), null, true).Field);
    }
}

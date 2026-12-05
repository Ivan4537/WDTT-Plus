using Tarvis.Core;

namespace Tarvis.Core.Tests;
public sealed class BrowserInteractionTests
{
    [Theory]
    [InlineData("https://vk.ru/opaque?state=opaque")]
    [InlineData("https://m.vk.ru/opaque")]
    [InlineData("https://id.vk.ru/opaque")]
    [InlineData("https://wdttplus.ru/opaque")]
    public void AllowsOnlyExecutionPages(string url) => Assert.True(BrowserInteraction.TrustedPage(url));
    [Theory]
    [InlineData("http://vk.ru/opaque")]
    [InlineData("https://vk.ru.foreign.example/opaque")]
    [InlineData("https://user@vk.ru/opaque")]
    [InlineData("https://vk.ru:444/opaque")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://foreign.example/opaque")]
    public void BlocksForeignAndLocalBrowserTargets(string url) => Assert.False(BrowserInteraction.TrustedPage(url));
    [Fact]
    public void SessionScopeSeparatesDeviceSlotAndBindingWithoutExposingTheirValues()
    {
        var device = Guid.NewGuid(); string binding = new string('b', 32);
        string scope = BrowserInteraction.SessionScope(device, 0, binding);
        Assert.Equal(scope, BrowserInteraction.SessionScope(device, 0, binding));
        Assert.NotEqual(scope, BrowserInteraction.SessionScope(device, 1, binding));
        Assert.NotEqual(scope, BrowserInteraction.SessionScope(device, 0, new string('c', 32)));
        Assert.NotEqual(scope, BrowserInteraction.SessionScope(Guid.NewGuid(), 0, binding));
        Assert.Matches("^[a-f0-9]{64}$", scope); Assert.DoesNotContain(binding, scope);
        Assert.Throws<ArgumentException>(() => BrowserInteraction.SessionScope(device, 3, binding));
    }
    [Theory] [InlineData("error:auto_no_result", true)] [InlineData("error:auto_check_not_sent", true)]
    [InlineData("error:cancelled", false)] [InlineData("error:timeout", false)] [InlineData("error:unknown", false)]
    public void OnlyBoundedAutomaticFailureMayContinue(string answer, bool expected) => Assert.Equal(expected, CaptchaInteraction.ContinuesAutomaticChain(answer));
    [Theory] [InlineData("auto", 25)] [InlineData("manual", 180)]
    public void PromptCarriesModeAndBoundedLifetime(string mode, int duration)
    {
        var prompt = CaptchaInteraction.Parse($"CAPTCHA_SOLVE|1-1|{mode}|https://api.vk.ru/opaque|synthetic-session", Guid.NewGuid(), 1, 100)!;
        Assert.Equal(mode, prompt.Mode); Assert.Equal(100 + duration, prompt.ExpiresAt);
    }
}

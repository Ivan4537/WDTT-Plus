using System.Text;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class CaptchaInteractionTests
{
    [Theory] [InlineData("https://foreign.invalid/captcha")] [InlineData("http://vk.ru/captcha")] [InlineData("https://vk.ru:444/captcha")] [InlineData("https://vk.ru@foreign.invalid/captcha")] [InlineData("https://vk.ru.foreign.invalid/captcha")]
    public void RejectsForeignChallengePages(string url) => Assert.Null(CaptchaInteraction.Parse($"CAPTCHA_SOLVE|1-1|manual|{url}|synthetic-session", Guid.NewGuid(), 1, 100));
    [Fact] public void CompletionIsBoundToServiceInstanceGenerationRequestAndExpiry()
    {
        var instance = Guid.NewGuid(); var queue = new CaptchaQueue();
        Assert.True(queue.Add(CaptchaInteraction.Parse("CAPTCHA_SOLVE|1-1|manual|https://api.vk.ru/captcha?session_token=synthetic-session|synthetic-session", instance, 3, 100)!, 100));
        Assert.False(queue.Take(new() { InstanceId = Guid.NewGuid(), Generation = 3, RequestId = "1-1", Result = "synthetic-success" }, 100));
        Assert.False(queue.Take(new() { InstanceId = instance, Generation = 4, RequestId = "1-1", Result = "synthetic-success" }, 100));
        Assert.False(queue.Take(new() { InstanceId = instance, Generation = 3, RequestId = "1-2", Result = "synthetic-success" }, 100));
        Assert.True(queue.Take(new() { InstanceId = instance, Generation = 3, RequestId = "1-1", Result = "synthetic-success" }, 101));
        Assert.False(queue.Take(new() { InstanceId = instance, Generation = 3, RequestId = "1-1", Result = "synthetic-success" }, 102));
        var expired = CaptchaInteraction.Parse("CAPTCHA_SOLVE|2-1|manual|https://api.vk.ru/captcha|synthetic-session", instance, 3, 100)!;
        queue.Add(expired, 100); Assert.Null(queue.First(281));
    }
    [Fact] public void OnlyExactProviderResponseSuppliesToken()
    {
        byte[] json = Encoding.UTF8.GetBytes("{\"response\":{\"success_token\":\"synthetic-success\"}}");
        Assert.Equal("synthetic-success", CaptchaInteraction.ReadSuccess("https://api.vk.ru/method/captchaNotRobot.check", json));
        Assert.Null(CaptchaInteraction.ReadSuccess("https://api.vk.ru/other", json));
        Assert.Null(CaptchaInteraction.ReadSuccess("https://foreign.invalid/method/captchaNotRobot.check", json));
        Assert.False(CaptchaInteraction.ValidResult("token\nSTOP")); Assert.False(CaptchaInteraction.ValidResult("token|STOP"));
    }
    [Fact] public void PromptAndAnswerDoNotLeakThroughToStringOrDiagnosticSnapshot()
    {
        var prompt = CaptchaInteraction.Parse("CAPTCHA_SOLVE|1-1|manual|https://vk.ru/captcha?session_token=synthetic-session|synthetic-session", Guid.NewGuid(), 1, 100)!;
        Assert.DoesNotContain("synthetic", prompt.ToString());
        Assert.DoesNotContain("synthetic", new CaptchaAnswer { Result = "synthetic-token" }.ToString());
        Assert.DoesNotContain("synthetic", new RpcResponse(PipeProtocol.Version, Guid.NewGuid(), true, "ok", Prompt: prompt).ToString());
        Assert.Equal("[protected protocol event]", new Redactor([]).Clean("CAPTCHA_SOLVE|1-1|manual|https://vk.ru/captcha|synthetic-session"));
    }
}

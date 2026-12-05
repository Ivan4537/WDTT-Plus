using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class VkTurnQueueTests
{
    private readonly Guid instance = Guid.NewGuid();
    private const long Now = 1800000000;
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private static StartRequest Start() => new() { Slot = 1, VkAuthorized = true, VkAccountScope = new string('a', 64), Connection = new() { Hashes = "hash_one,hash_two" } };
    private static string Frame(string hash = "hash_one", string nonce = Nonce) => $"VK_AUTH_REQUEST|{nonce}|{VkTurnQueue.Digest(hash)}|100|turn";
    [Fact]
    public void PromptIsRestrictedToConfiguredHashAndProfileScope()
    {
        var q = new VkTurnQueue(); var start = Start();
        Assert.False(q.Add(Frame("unconfigured"), instance, 7, start, false, Now));
        start.VkAuthorized = false; Assert.False(q.Add(Frame(), instance, 7, start, false, Now));
        start.VkAuthorized = true; Assert.True(q.Add(Frame(), instance, 7, start, true, Now));
        var prompt = q.First(Now)!; Assert.Equal(start.VkAccountScope, prompt.Scope); Assert.Equal(1, prompt.Slot); Assert.Equal("check", prompt.Kind);
    }
    [Fact]
    public void RejectsWrongGenerationReplayExpiredAndInvalidPayload()
    {
        var q = new VkTurnQueue(); Assert.True(q.Add(Frame(), instance, 7, Start(), false, Now));
        var answer = new VkTurnAnswer { InstanceId = instance, Generation = 6, RequestId = Nonce, Payload = VkTurnQueue.Encode(new { code = "LOGIN_REQUIRED" }) };
        Assert.Null(q.Take(answer, instance, 7, Now)); answer.Generation = 7;
        Assert.NotNull(q.Take(answer, instance, 7, Now)); Assert.Null(q.Take(answer, instance, 7, Now));
        Assert.False(q.Add(Frame(), instance, 7, Start(), false, Now + 1));
        Assert.True(q.Add(Frame(nonce: new string('a', 32)), instance, 7, Start(), false, Now));
        Assert.Null(q.First(Now + 86));
    }
    [Fact]
    public void TokensCannotPassThroughTurnReplyContract()
    {
        var q = new VkTurnQueue(); Assert.True(q.Add(Frame(), instance, 7, Start(), false, Now));
        var answer = new VkTurnAnswer { InstanceId = instance, Generation = 7, RequestId = Nonce,
            Payload = VkTurnQueue.Encode(new { ok = true, access_token = "secret", username = "u", password = "p", addresses = new[] { "turn:relay.example:443" }, until = (Now + 60) * 1000 }) };
        Assert.Null(q.Take(answer, instance, 7, Now));
        answer.Payload = VkTurnQueue.Encode(new VkTurnCredentials(true, "u", "p", ["turn:relay.example:443"], (Now + 60) * 1000));
        Assert.StartsWith("VK_AUTH_RESULT|", q.Take(answer, instance, 7, Now));
        Assert.DoesNotContain("secret", answer.ToString());
    }
    [Theory]
    [InlineData("VK_ACCOUNT_V1|ANON_BLOCKED", "ANON_BLOCKED")]
    [InlineData("VK_ACCOUNT_V1|API_REFRESH_REQUIRED", "API_REFRESH_REQUIRED")]
    [InlineData("VK_ACCOUNT_V1|CAPTCHA_REQUIRED", "CAPTCHA_REQUIRED")]
    public void AccountEventsHaveStablePrivateDataFreeMessages(string line, string code)
    { var result = RuntimeEvents.Parse(line, Start(), false); Assert.Equal("vk_issue", result?.Kind); Assert.Equal(code, result?.Value); }
}

using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class BrowserCaptchaTests
{
    private static string Signal(string state, string nonce = "synthetic", string frame = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") =>
        JsonSerializer.Serialize(new { kind = "wdtt-captcha-view", nonce, frame, state });

    [Theory]
    [InlineData("checkbox", true, false)]
    [InlineData("waiting", true, false)]
    [InlineData("manual", true, true)]
    [InlineData("error", true, true)]
    [InlineData("clear", false, false)]
    public void VisibilitySignalsNeverGrantAnOperation(string state, bool active, bool manual)
    {
        var signal = BrowserCaptcha.Read("https://id.vk.ru/opaque", Signal(state), "synthetic");
        Assert.NotNull(signal); Assert.Equal(active, signal.Active); Assert.Equal(manual, signal.Manual);
        var session = new BrowserSession(); session.Lock(); session.Verify(signal.Active);
        Assert.False(session.CanFallback); Assert.True(session.Locked);
    }

    [Theory]
    [InlineData("https://wdttplus.ru/opaque")]
    [InlineData("https://id.vk.ru.foreign.example/opaque")]
    [InlineData("https://user@id.vk.ru/opaque")]
    [InlineData("http://id.vk.ru/opaque")]
    public void OtherSourcesCannotRevealThePage(string source) => Assert.Null(BrowserCaptcha.Read(source, Signal("manual"), "synthetic"));

    [Fact]
    public void OldNoncesInvalidFramesAndUnboundedDataAreIgnored()
    {
        foreach (string value in new[] { Signal("manual", "old"), Signal("manual", frame: "wrong"), Signal("unknown"), "null", "{}", "[]", new string('a', 513) })
            Assert.Null(BrowserCaptcha.Read("https://id.vk.ru/opaque", value, "synthetic"));
    }
}

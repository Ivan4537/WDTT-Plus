using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ServerRejectionTests
{
    private static StartRequest Request() => new()
    {
        DeviceId = Guid.NewGuid().ToString("D"),
        Connection = new() { Host = "vpn.example", Password = "test-password", Hashes = "test-hash" }
    };

    [Theory]
    [InlineData("wrong_password", "пароль")]
    [InlineData("expired", "Срок")]
    [InlineData("device_mismatch", "другому устройству")]
    [InlineData("deactivated", "отключён")]
    [InlineData("server_storage", "сохранить")]
    [InlineData("denied", "отклонил")]
    public void ServerDenialBecomesAnActionableFailure(string code, string explanation)
    {
        var parsed = RuntimeEvents.Parse("SERVER_REJECTED_V1|" + code, Request(), false);
        Assert.NotNull(parsed);
        Assert.Equal("error", parsed.Kind);
        Assert.Equal("error", parsed.Level);
        Assert.Equal("server_" + code, parsed.Value);
        Assert.Contains(explanation, parsed.Message);
        Assert.Null(RuntimeEvents.Parse("SERVER_REJECTED_V1|" + code, Request(), true));
    }

    [Theory]
    [InlineData("SERVER_REJECTED_V1|private-reason")]
    [InlineData("SERVER_REJECTED_V1|device_mismatch|secret")]
    [InlineData("SERVER_REJECTED_V1|device_mismatch\nsecret")]
    [InlineData("prefix SERVER_REJECTED_V1|device_mismatch")]
    public void RejectionCannotImportRawServerText(string frame) =>
        Assert.Null(RuntimeEvents.Parse(frame, Request(), false));

    [Fact]
    public void RejectedDeviceIsVisibleInConnectionCardAndNoticeAndOffersRetry()
    {
        var parsed = RuntimeEvents.Parse("SERVER_REJECTED_V1|device_mismatch", Request(), false)!;
        var journal = new ConnectionJournal();
        journal.Add(parsed.Message, parsed.Level, stateChange: true, slot: 2, code: parsed.Value);
        var failed = new ServiceSnapshot("error", 2, 8, "vpn", "Ethernet", journal.Snapshot());
        Assert.Equal("server_device_mismatch", failed.Logs.Single().Code);
        Assert.Contains("другому устройству", ConnectionPresentation.Summary(failed));
        Assert.False(ConnectionPresentation.InProgress(failed.State));
        Assert.Equal("Повторить", ConnectionPresentation.RuntimeAction(failed));
        var notices = new ConnectionNoticeState();
        notices.Begin("Подключаемся…");
        var notice = notices.Update(failed)!;
        Assert.Equal("error", notice.Level);
        Assert.Contains("другому устройству", notice.Text);
        Assert.Null(notices.Update(failed));
    }
}

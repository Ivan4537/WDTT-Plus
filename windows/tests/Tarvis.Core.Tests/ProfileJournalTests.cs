using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProfileJournalTests
{
    [Fact]
    public void ConnectionReportKeepsGeneralEventsAndOperationProfileWithoutOtherProfiles()
    {
        var history = new JournalHistory();
        history.Observe(Guid.NewGuid(), [new(1, "info", "Служба запущена", 1, null, 100),
            new(2, "info", "Прокси готов", 1, 1, 200),
            new(3, "warning", "Другой профиль", 1, 2, 300)]);
        history.AddAction(0, "warning", "Ошибка первого профиля");
        var active = new ServiceSnapshot("proxy_ready", 1, 4, "socks5", "Ethernet", []);

        var report = history.ForConnection(ConnectionDiagnostics.ReportSlot(active, selectedSlot: 2));

        Assert.Equal(new int?[] { null, 1 }, report.Select(x => x.Slot));
        Assert.Contains(report, x => x.Message == "Служба запущена");
        Assert.Contains(report, x => x.Message == "Прокси готов");
        Assert.Equal(4, history.All().Length);
    }

    [Fact]
    public void BusyProfileDoesNotEvictOtherProfileAndSameTextNeverMergesAcrossProfiles()
    {
        var journal = new ConnectionJournal(); journal.Add("VPN готов", stateChange: true, slot: 0);
        for (int i = 0; i < 500; i++) journal.Add("Состояние " + i, stateChange: true, slot: 1);
        Assert.Contains(journal.Snapshot(), x => x.Slot == 0 && x.Message == "VPN готов");
        Assert.True(journal.Snapshot().Length <= 50);
        Assert.Equal(2, ConnectionJournal.Compact([new(1, "info", "VPN готов", 1, 0), new(2, "info", "VPN готов", 1, 1)]).Count);
    }
    [Fact]
    public void SnapshotFitsPipeEnvelopeEvenWithLongUnicodeMessagesFromEveryProfile()
    {
        var journal = new ConnectionJournal();
        for (int slot = 0; slot < 3; slot++) for (int i = 0; i < 100; i++)
            journal.Add(new string('Ж', 800), stateChange: true, slot: slot);
        var rows = journal.Snapshot();
        Assert.All(Enumerable.Range(0, 3), slot => Assert.Contains(rows, x => x.Slot == slot));
        var snapshot = new ServiceSnapshot("disconnected", null, 1, "", "", rows);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(new RpcResponse(PipeProtocol.Version, Guid.NewGuid(), true, "ok", snapshot), PipeProtocol.Json).Length < PipeProtocol.MaxFrameBytes);
    }
    [Fact]
    public void PollsAndServiceRestartsRetainProfileHistoryWithoutDuplicateOrRegressingCounters()
    {
        var history = new JournalHistory(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        history.Observe(first, [new(1, "info", "Канал отвечает", 1, 0, 100)]);
        history.Observe(first, [new(1, "info", "Канал отвечает", 37, 0, 200)]);
        history.Observe(first, [new(1, "info", "Канал отвечает", 2, 0, 120)]);
        history.Observe(second, [new(1, "info", "Новое подключение", 1, 1, 300)]);
        Assert.Equal(37, Assert.Single(history.ForSlot(0)).Repeats);
        Assert.Single(history.ForSlot(1)); Assert.Empty(history.ForSlot(null));
        history.AddAction(null, "warning", "Сохранить настройки не удалось");
        Assert.Single(history.ForSlot(null)); Assert.Equal(3, history.All().Length);
    }
    [Theory]
    [InlineData("sharing_network_unavailable", true)]
    [InlineData("sharing_state_unconfirmed", true)]
    [InlineData("sharing_windows_failed", true)]
    [InlineData("profile_validation", true)]
    [InlineData("sharing_untrusted_detail", false)]
    public void RecognizedSharingCodesSurviveTheHistoryPrivacyFilter(string code, bool recognized)
    {
        var history = new JournalHistory();
        history.AddAction(0, "warning", "Подключение не выполнено", code);
        history.Observe(Guid.NewGuid(), [new(1, "warning", "Раздача не включена", 1, 1, 100) { Code = code }]);
        string expected = recognized ? code : "";
        Assert.Equal(expected, Assert.Single(history.ForSlot(0)).Code);
        Assert.Equal(expected, Assert.Single(history.ForSlot(1)).Code);
        Assert.True(history.HasSlot(0)); Assert.True(history.HasSlot(1));
    }

    [Fact]
    public void MetadataOfExpectedActionsBecomesReadableGeneralHistoryWhileActualCrashesStayTechnical()
    {
        string input = "2026-11-11T12:24:21.2554378+00:00 · Operation · TARVIS 21.0.0.0\nКод: main_password\nTarvis.Admin.AdminException · HRESULT 0x80131500\n" +
            "2026-11-11T12:25:12.7661870+00:00 · Operation · TARVIS 21.0.0.0\nКод: main_password\nTarvis.Admin.AdminException · HRESULT 0x80131500\n" +
            "2026-11-11T12:26:12.7661870+00:00 · Interface · TARVIS 21.0.0.0\nSystem.InvalidOperationException · HRESULT 0x80131509\nhttps://private.invalid/?token=secret\n";
        var parsed = SavedFailureHistory.Read(input);
        Assert.Equal(2, parsed.Operations.Count); Assert.All(parsed.Operations, x => Assert.Null(x.Slot));
        Assert.Equal(2, Assert.Single(ConnectionJournal.Compact(parsed.Operations)).Count);
        Assert.Contains("главный пароль", parsed.Operations[0].Message); Assert.DoesNotContain("main_password", parsed.Operations[0].Message);
        Assert.Contains("System.InvalidOperationException", parsed.Technical);
        Assert.DoesNotContain("AdminException", parsed.Technical); Assert.DoesNotContain("secret", parsed.Technical);
    }
}

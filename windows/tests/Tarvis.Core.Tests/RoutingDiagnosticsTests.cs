using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RoutingDiagnosticsTests
{
    private static StartRequest Start() => new()
    {
        Slot = 0, Mode = "vpn",
        Routing = new() { Mode = "include", Rules = ["video.example.test", "empty.example.test"] }
    };

    [Theory]
    [InlineData("ROUTING_DOMAIN_V1|no_ipv4|empty.example.test|0", "routing_detail", "warning", "A-записей")]
    [InlineData("ROUTING_DOMAIN_V1|ok|video.example.test|8", "routing_detail", "info", "8")]
    [InlineData("VPN_ROUTING_ERROR_V1|not_found|empty.example.test|0", "error", "error", "не существует")]
    [InlineData("VPN_ROUTING_ERROR_V1|timeout|video.example.test|0", "error", "error", "время ожидания")]
    [InlineData("VPN_ROUTING_ERROR_V1|dns_error|video.example.test|0", "error", "error", "ответ DNS")]
    [InlineData("VPN_ROUTING_ERROR_V1|address_limit|video.example.test|65", "error", "error", "65")]
    [InlineData("VPN_ROUTING_ERROR_V1|route_limit|-|4097", "error", "error", "4096")]
    [InlineData("VPN_ROUTING_ERROR_V1|empty_rules|-|0", "error", "error", "не осталось")]
    public void ReportsConcreteCauses(string frame, string kind, string level, string text)
    {
        var parsed = RuntimeEvents.Parse(frame, Start(), false);
        Assert.NotNull(parsed); Assert.Equal(kind, parsed.Kind); Assert.Equal(level, parsed.Level);
        Assert.Contains(text, parsed.Message); Assert.DoesNotContain("конфигурация сервера", parsed.Message);
        Assert.True(FailureDiagnostics.KnownCode(parsed.Value));
        Assert.Equal("Правила VPN", ConnectionCorrections.Runtime(parsed.Value, null, null, false).Section);
    }

    [Fact] public void PlanIncludesCountsAndSkipCount()
    {
        var parsed = RuntimeEvents.Parse("ROUTING_PLAN_V1|2|2|8|9|1", Start(), false)!;
        Assert.Equal("routing_plan", parsed.Kind); Assert.Equal(1, parsed.Index);
        Assert.Contains("маршрутов — 9", parsed.Message);
    }

    [Theory]
    [InlineData("VPN_ROUTING_ERROR_V1|timeout|unconfigured.example.test|0")]
    [InlineData("VPN_ROUTING_ERROR_V1|private_token|video.example.test|0")]
    [InlineData("ROUTING_DOMAIN_V1|ok|video.example.test|65")]
    [InlineData("ROUTING_DOMAIN_V1|no_ipv4|empty.example.test|1")]
    [InlineData("ROUTING_DOMAIN_V1|timeout|video.example.test|8")]
    [InlineData("VPN_ROUTING_ERROR_V1|not_found|video.example.test|8")]
    [InlineData("VPN_ROUTING_ERROR_V1|empty_rules|video.example.test|0")]
    [InlineData("VPN_ROUTING_ERROR_V1|route_limit|-|12")]
    [InlineData("ROUTING_PLAN_V1|9|2|8|9|1")]
    [InlineData("ROUTING_PLAN_V1|2|2|8|9|3")]
    [InlineData("ROUTING_DOMAIN_V1|ok|video.example.test|8\nsecret")]
    public void RejectsUnboundMalformedAndSecretBearingFrames(string frame)
        => Assert.Null(RuntimeEvents.Parse(frame, Start(), false));

    [Fact] public void HashChecksAndProxyDoNotInterpretRoutingFrames()
    {
        Assert.Null(RuntimeEvents.Parse("ROUTING_BEGIN_V1", Start(), true));
        var proxy = Start(); proxy.Mode = "socks5";
        Assert.Null(RuntimeEvents.Parse("ROUTING_BEGIN_V1", proxy, false));
    }

    private static ServiceSnapshot Ready(long generation = 7) => new("vpn_ready", 0, generation, "vpn", "Ethernet",
        [new(10, "info", "Правила VPN: пропущено 1.", 1, 0) { Code = "routing_skipped_7_1" }], InstanceId: Guid.NewGuid());

    [Fact] public void PartialRulesRemainVisibleAfterReadyAndPolling()
    {
        var state = Ready(); var notices = new ConnectionNoticeState(); notices.Begin("Подключаемся…");
        var warning = notices.Update(state);
        Assert.NotNull(warning); Assert.Equal("warning", warning.Level); Assert.Equal("routing_no_ipv4", warning.Code);
        Assert.Null(notices.Update(state));
        notices.Release(); Assert.Null(notices.Update(state));
    }
    [Fact] public void OldGenerationAndOtherProfilesDoNotLeakWarnings()
    {
        Assert.Equal(0, RoutingDiagnostics.SkippedCount(Ready(8)));
        Assert.Equal(0, RoutingDiagnostics.SkippedCount(Ready() with { Slot = 1 }));
        Assert.Equal(0, RoutingDiagnostics.SkippedCount(Ready() with { State = "disconnected" }));
    }

    [Fact] public void TechnicalReportExplainsTheFailureWithoutExportingDomainNamesOrRawMessages()
    {
        var state = Ready() with { State = "error", Logs = [new(11, "error", "raw secret private.example", 1, 0) { Code = "routing_timeout" }] };
        string report = DiagnosticReport.Build(state, null);
        Assert.Contains("истекло время ожидания DNS", report);
        Assert.Contains("routing_timeout", report);
        Assert.DoesNotContain("private.example", report); Assert.DoesNotContain("secret", report);
        Assert.Contains("неполным списком", DiagnosticReport.Build(Ready(), null));
        Assert.Empty(RoutingDiagnostics.Report(state with { Slot = 1 }));
        Assert.Contains("routing_timeout", DiagnosticReport.Build(state with { Mode = "" }, null));
        Assert.Equal("Правила VPN", ConnectionCorrections.Runtime("ok", state with { Mode = "" }, null, false).Section);
        var newer = state with { Logs = [.. state.Logs, new(12, "warning", "Иная ошибка", 1, 0)] };
        Assert.Empty(RoutingDiagnostics.FailureCode(newer));
        Assert.Empty(RoutingDiagnostics.Report(newer));
    }

    [Fact] public void CurrentRoutingWarningSurvivesJournalChurnWithinTheExistingEnvelope()
    {
        var journal = new ConnectionJournal();
        journal.Add("Правила VPN: пропущено 1.", slot: 0, code: "routing_skipped_7_1");
        var pinned = Assert.Single(journal.Snapshot());
        for (int i = 0; i < 180; i++) journal.Add("Другое событие " + i, slot: i % 3);
        Assert.DoesNotContain(journal.Snapshot(), entry => entry.Sequence == pinned.Sequence);
        var logs = journal.Snapshot(pinned);
        Assert.InRange(logs.Length, 1, 50); Assert.Single(logs, entry => entry.Sequence == pinned.Sequence);
        Assert.Equal(1, RoutingDiagnostics.SkippedCount(Ready() with { Logs = logs }));
        Assert.True(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(logs, PipeProtocol.Json).Length <= 40 * 1024 + 2);
    }
}

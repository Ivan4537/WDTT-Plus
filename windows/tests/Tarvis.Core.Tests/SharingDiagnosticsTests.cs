using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class SharingDiagnosticsTests
{
    [Fact]
    public void ReportIncludesNumericWindowsFailureWithoutArbitraryMessageText()
    {
        var entry = new LogEntry(1, "warning", "Sensitive fixture text. Этап: сеть устройств; код Windows: 0x80070005.", 1) { Code = "sharing_windows_denied" };
        Assert.Equal("Этап: сеть устройств; код Windows: 0x80070005.", SharingDiagnostics.Detail([entry]));
        Assert.Null(SharingDiagnostics.Detail([entry with { Message = "Этап: arbitrary sensitive value; код Windows: 0x80070005." }]));
        Assert.Null(SharingDiagnostics.Detail([entry with { Message = entry.Message + " trailing sensitive text" }]));
        Assert.Null(SharingDiagnostics.Detail([entry with { Code = "other" }]));
    }
}

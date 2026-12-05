using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class SupportDiagnosticsTests
{
    [Fact]
    public void ReportKindsStayDistinctWithSharedClientMetadata()
    {
        DiagnosticFact[] facts = [new("Приложение", "Версия", "21.0.0")];
        string app = SupportDiagnostics.Build(facts, "Состояние: отключено", "", []);
        string network = SupportDiagnostics.Build(facts, "HTTPS: тайм-аут", "", [], networkReport: true);
        Assert.StartsWith("Диагностика приложения и устройства TARVIS", app);
        Assert.StartsWith("Диагностика подключения TARVIS", network);
        Assert.Contains("Версия: 21.0.0", network);
        Assert.Contains("Платформа: Windows", network);
        Assert.DoesNotContain("HTTPS", app);
        Assert.DoesNotContain("Диагностика сервера", app);
    }

    [Fact]
    public void ComponentFingerprintIdentifiesContentAndNeverExportsMissingPaths()
    {
        string folder = Path.Combine(Path.GetTempPath(), "wdtt-diagnostic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "component.dll");
            File.WriteAllText(path, "abc");
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", SupportDiagnostics.ComponentSha256(path));
            File.WriteAllText(path, "changed");
            Assert.NotEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", SupportDiagnostics.ComponentSha256(path));
            Assert.Equal("не удалось прочитать", SupportDiagnostics.ComponentSha256(Path.Combine(folder, "private-missing.dll")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void FailureReportKeepsStackAndHresultButDropsMessagesAndPaths()
    {
        string original;
        try { throw new InvalidOperationException("private-value https://invalid.example/secret"); }
        catch (Exception error) { original = FailureDiagnostics.Format(error, FailureArea.Interface, "timeout"); }
        string clean = SupportDiagnostics.SafeFailureLog(original + "\npassword=private-value\nC:\\Users\\private-user\\file\n");
        Assert.Contains("System.InvalidOperationException · HRESULT 0x", clean);
        Assert.Contains("Код: timeout", clean);
        Assert.Contains(nameof(FailureReportKeepsStackAndHresultButDropsMessagesAndPaths), clean);
        Assert.DoesNotContain("private-value", clean); Assert.DoesNotContain("private-user", clean);
        Assert.DoesNotContain("private-value", FailureDiagnostics.Format(new Exception(), FailureArea.Operation, "private-value"));
    }

    [Fact]
    public void AppCrashExportsOnlyRelevantAllowlistedMetadata()
    {
        string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><TimeCreated SystemTime="2026-11-09T10:20:30Z"/><Computer>private-machine</Computer></System>
              <EventData><Data Name="AppName">Tarvis.App.exe</Data><Data Name="AppVersion">21.0.0.0</Data>
                <Data Name="ModuleName">combase.dll</Data><Data Name="ModuleVersion">10.0.19041.1</Data>
                <Data Name="ExceptionCode">800f1000</Data><Data Name="FaultingOffset">00000000000261d2</Data>
                <Data Name="AppPath">C:\Users\private-user\app.exe</Data></EventData>
            </Event>
            """;
        var crash = SupportDiagnostics.ParseCrash(xml);
        Assert.NotNull(crash); Assert.Equal("combase.dll", crash.Module); Assert.Equal("800f1000", crash.ExceptionCode);
        string report = SupportDiagnostics.Build([], "", "", [crash]);
        Assert.DoesNotContain("private-", report); Assert.DoesNotContain("AppPath", report);
        Assert.Null(SupportDiagnostics.ParseCrash(xml.Replace("Tarvis.App.exe", "another.exe")));
        Assert.Equal("другой модуль", SupportDiagnostics.ParseCrash(xml.Replace("combase.dll", "private-module.dll"))!.Module);
    }

    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><x>&x;</x>")]
    [InlineData("<Event>")]
    public void InvalidOrEntityBearingCrashRecordsAreRejected(string xml) => Assert.Null(SupportDiagnostics.ParseCrash(xml));
}

using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class FailureDiagnosticsTests
{
    [Fact]
    public void Report_keeps_error_identity_without_messages_data_or_source_paths()
    {
        const string secret = "private-password-https://private.test/?token=confidential";
        Exception error;
        try { throw new InvalidOperationException(secret, new IOException(secret)); }
        catch (Exception caught) { caught.Data["profile"] = secret; error = caught; }
        string report = FailureDiagnostics.Format(error, FailureArea.Interface);
        Assert.Contains("System.InvalidOperationException", report);
        Assert.Contains("System.IO.IOException", report);
        Assert.Contains("HRESULT 0x", report);
        Assert.Contains(nameof(Report_keeps_error_identity_without_messages_data_or_source_paths), report);
        Assert.DoesNotContain(secret, report);
        Assert.DoesNotContain(".cs:", report);
        Assert.DoesNotContain("/home/", report);
    }

    [Fact]
    public void Report_bounds_nested_errors()
    {
        Exception error = new IOException("private");
        for (int i = 0; i < 100; i++) error = new InvalidOperationException("private", error);
        string report = FailureDiagnostics.Format(error, FailureArea.Operation);
        Assert.Equal(4, report.Split("HRESULT").Length - 1);
        Assert.DoesNotContain("private", report);
    }
}

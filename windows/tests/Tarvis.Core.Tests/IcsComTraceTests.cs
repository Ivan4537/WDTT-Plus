using System.Runtime.InteropServices;
using System.Text.Json;
using Tarvis.Platform;

namespace Tarvis.Core.Tests;

public sealed class IcsComTraceTests
{
    public sealed class WindowsIcsFactAttribute : FactAttribute
    {
        public WindowsIcsFactAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Requires Windows COM error information."; }
    }
    [WindowsIcsFact]
    public void NativeErrorInfoIsReadBeforeTheNextComObservation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var lines = new List<string>();
        var trace = new IcsComTrace(Guid.NewGuid(), 0, lines.Add, IcsErrorDetails.Capture);
        var failure = new COMException("Managed fallback description", unchecked((int)0x80040201));
        Assert.Same(failure, Assert.Throws<COMException>(() => trace.Call<int>("mutation", "EnableSharing", null, () =>
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            Assert.Equal(0, CreateErrorInfo(out var create));
            nint unknown = 0, info = 0;
            try
            {
                var sourceId = Guid.Parse("9F824A32-4E77-463F-8563-4C1CD835A91D"); create.SetGUID(ref sourceId);
                create.SetSource("WDTT.IcsTest"); create.SetDescription("Native ICS test description");
                unknown = Marshal.GetIUnknownForObject(create);
                var iid = Guid.Parse("1CF2B120-547D-101B-8E65-08002B2BD119");
                Assert.Equal(0, Marshal.QueryInterface(unknown, in iid, out info));
                Assert.Equal(0, SetErrorInfo(0, info));
            }
            finally
            {
                if (info != 0) Marshal.Release(info);
                if (unknown != 0) Marshal.Release(unknown);
                Marshal.ReleaseComObject(create);
            }
            throw failure;
        })));
        try
        {
            using var entry = JsonDocument.Parse(lines[1]);
            var info = entry.RootElement.GetProperty("detail").GetProperty("error_info");
            Assert.True(info.GetProperty("available").GetBoolean());
            Assert.Equal("WDTT.IcsTest", info.GetProperty("source").GetString());
            Assert.Equal("Native ICS test description", info.GetProperty("description").GetString());
            Assert.Contains("Managed fallback description", lines[1]);
        }
        finally { _ = SetErrorInfo(0, 0); }
    }
    [DllImport("oleaut32.dll")] private static extern int CreateErrorInfo([MarshalAs(UnmanagedType.Interface)] out ICreateErrorInfo value);
    [DllImport("oleaut32.dll")] private static extern int SetErrorInfo(uint reserved, nint value);
    [ComImport, Guid("22F03340-547D-101B-8E65-08002B2BD119"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateErrorInfo
    {
        void SetGUID([In] ref Guid guid);
        void SetSource([MarshalAs(UnmanagedType.LPWStr)] string source);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void SetHelpFile([MarshalAs(UnmanagedType.LPWStr)] string helpFile);
        void SetHelpContext(uint context);
    }
    [Fact]
    public void ErrorDetailsAreCapturedBeforeErrorLoggingOrAnotherObservation()
    {
        var sequence = new List<string>();
        var lines = new List<string>();
        var original = new COMException("Windows refused ICS", unchecked((int)0x80040201));
        var trace = new IcsComTrace(Guid.NewGuid(), 0, line => { sequence.Add("log"); lines.Add(line); },
            error => { Assert.Same(original, error); sequence.Add("capture"); return new { reason = error.Message }; });
        Assert.Same(original, Assert.Throws<COMException>(() => trace.Call<int>("mutation", "EnableSharing", null,
            () => { sequence.Add("call"); throw original; })));
        Assert.Equal(new[] { "log", "call", "capture", "log" }, sequence);
        trace.State("after", Guid.NewGuid(), false, null);
        Assert.Contains("Windows refused ICS", lines[1]);
        Assert.DoesNotContain("reason", lines[2]);
    }

    [Fact]
    public void FailedDetailCaptureDoesNotReplaceOriginalError()
    {
        var failure = new COMException("original", unchecked((int)0x80040201));
        var trace = new IcsComTrace(Guid.NewGuid(), 0, _ => throw new IOException(), _ => throw new InvalidOperationException());
        Assert.Same(failure, Assert.Throws<COMException>(() => trace.Call<int>("mutation", "EnableSharing", null, () => throw failure)));
    }

    [Fact]
    public void QuietPollingKeepsFailuresButDoesNotOverwriteUsefulLogWithSuccesses()
    {
        var lines = new List<string>();
        string correlation = Guid.NewGuid().ToString("N");
        var trace = new IcsComTrace(Guid.Empty, null, lines.Add, operationId: correlation, failuresOnly: true);
        for (int i = 0; i < 100; i++) trace.Call("read", "SharingEnabled", null, () => false);
        Assert.Empty(lines);
        Assert.Throws<COMException>(() => trace.Call<int>("read", "SharingEnabled", null, () => throw new COMException()));
        using var record = JsonDocument.Parse(Assert.Single(lines));
        Assert.Equal(correlation, record.RootElement.GetProperty("operation").GetString());
        Assert.Equal(2, record.RootElement.GetProperty("schema").GetInt32());
    }

    [Fact]
    public void SystemDescriptionsAreBoundedAndCredentialPatternsAreRemoved()
    {
        string cleaned = IcsErrorDetails.Clean("Failure password=verysecret token=hidden https://host.invalid/private\0" + new string('x', 10000))!;
        Assert.DoesNotContain("verysecret", cleaned);
        Assert.DoesNotContain("hidden", cleaned);
        Assert.DoesNotContain("host.invalid", cleaned);
        Assert.DoesNotContain('\0', cleaned);
        Assert.True(cleaned.Length <= 2400);
        var detail = JsonSerializer.Serialize(IcsErrorDetails.Capture(new IOException("never dump arbitrary IO text",
            new COMException("Windows ICS rejected the role", unchecked((int)0x80040201)))));
        Assert.DoesNotContain("never dump arbitrary IO text", detail);
        Assert.Contains("Windows ICS rejected the role", detail);
        Assert.Contains("0x80040201", detail);
    }

    [Fact]
    public void FailedComCallKeepsOriginalExceptionAndNumericReason()
    {
        var lines = new List<string>();
        var trace = new IcsComTrace(Guid.NewGuid(), 0, lines.Add);
        var failure = new COMException("private external response", unchecked((int)0x80040201));
        Assert.Same(failure, Assert.Throws<COMException>(() => trace.Call<int>("mutation", "EnableSharing", null, () => throw failure)));
        Assert.Equal(2, lines.Count);
        using var result = JsonDocument.Parse(lines[1]);
        Assert.Equal("0x80040201", result.RootElement.GetProperty("hresult").GetString());
        Assert.Equal("error", result.RootElement.GetProperty("state").GetString());
        Assert.DoesNotContain("private external response", string.Join('\n', lines));
    }
    [Fact]
    public void UnavailableLogDoesNotPreventComCall()
    {
        var trace = new IcsComTrace(Guid.NewGuid(), 1, _ => throw new IOException("unavailable"));
        Assert.Equal(42, trace.Call("mutation", "EnableSharing", null, () => 42));
        var failure = new COMException("hidden", unchecked((int)0x80070005));
        Assert.Same(failure, Assert.Throws<COMException>(() => trace.Call<int>("mutation", "EnableSharing", null, () => throw failure)));
    }
    [Fact]
    public void OptionalObservationCannotReplaceMutationOutcome()
    {
        var lines = new List<string>();
        var trace = new IcsComTrace(Guid.NewGuid(), null, lines.Add);
        trace.Observe("after", () => throw new COMException("hidden", unchecked((int)0x80070005)));
        using var result = JsonDocument.Parse(Assert.Single(lines));
        Assert.Equal("unavailable", result.RootElement.GetProperty("state").GetString());
        Assert.Equal("0x80070005", result.RootElement.GetProperty("hresult").GetString());
    }
    [Fact]
    public void ArbitraryReturnedStringsAreNotRecorded()
    {
        var lines = new List<string>();
        var trace = new IcsComTrace(Guid.NewGuid(), 0, lines.Add);
        Assert.Equal("secret-network-name", trace.Call("before", "property", null, () => "secret-network-name"));
        Assert.DoesNotContain("secret-network-name", string.Join('\n', lines));
    }
    [Theory]
    [InlineData(null, "disabled")]
    [InlineData(0, "public")]
    [InlineData(1, "private")]
    public void StateIsCorrelatedAndUsesReadableRoles(int? role, string name)
    {
        var lines = new List<string>(); var id = Guid.NewGuid();
        var trace = new IcsComTrace(id, role, lines.Add);
        trace.State("before", id, role.HasValue, role);
        trace.State("after", id, role.HasValue, role);
        using var before = JsonDocument.Parse(lines[0]); using var after = JsonDocument.Parse(lines[1]);
        Assert.Equal(before.RootElement.GetProperty("operation").GetString(), after.RootElement.GetProperty("operation").GetString());
        Assert.Equal(id.ToString("D"), before.RootElement.GetProperty("network").GetString());
        Assert.Equal(name, before.RootElement.GetProperty("requested_role").GetString());
        Assert.Contains("role=" + name, after.RootElement.GetProperty("value").GetString());
    }
}

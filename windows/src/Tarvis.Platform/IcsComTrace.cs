using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tarvis.Platform;

// Diagnostic builds only. System error descriptions stay in the protected log;
// never record profile documents, credentials or COM objects themselves.
internal sealed class IcsComTrace(Guid target, int? role, Action<string> append,
    Func<Exception, object>? captureFailure = null, string? operationId = null, bool failuresOnly = false)
{
    internal string Operation { get; } = Guid.TryParseExact(operationId, "N", out var id) ? id.ToString("N") : Guid.NewGuid().ToString("N");
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    internal static bool Enabled
    {
        get
        {
#if TARVIS_ICS_COM_DIAGNOSTICS
            return true;
#else
            return false;
#endif
        }
    }
    [SupportedOSPlatform("windows")]
    internal static void HelperStarted()
    {
        if (!Enabled) return;
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!identity.IsSystem) return;
            new IcsComTrace(Guid.Empty, null, IcsComLog.Append).Record("helper", "RunHelper", "started",
                value: $"UTF-8; platform_mvid={typeof(IcsComTrace).Module.ModuleVersionId:D}");
        }
        catch { }
    }
    [SupportedOSPlatform("windows")]
    internal static IcsComTrace? Start(Guid target, int? role, string action = "SetRole", string? operationId = null, bool failuresOnly = false)
    {
        if (!Enabled) return null;
        var trace = new IcsComTrace(target, role, IcsComLog.Append, IcsErrorDetails.Capture, operationId, failuresOnly);
        trace.Record("request", action, "begin");
        try
        {
            using var process = Process.GetCurrentProcess();
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            trace.Record("request", "context", "observed", value:
                $"session={process.SessionId}; system={identity.IsSystem}; apartment={Thread.CurrentThread.GetApartmentState()}; platform_mvid={typeof(IcsComTrace).Module.ModuleVersionId:D}; version={typeof(IcsComTrace).Assembly.GetName().Version}");
        }
        catch { }
        return trace;
    }
    internal T Call<T>(string phase, string method, Guid? network, Func<T> call)
    {
        Record(phase, method, "begin", network);
        var watch = Stopwatch.StartNew();
        try
        {
            T result = call();
            // Only primitive state is eligible. A string returned by COM can
            // contain a network name or arbitrary external text.
            string? value = result switch
            {
                bool flag => flag ? "true" : "false",
                int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null
            };
            Record(phase, method, "ok", network, "0x00000000", value, watch.Elapsed.TotalMilliseconds);
            return result;
        }
        catch (Exception error)
        {
            Failure(phase, method, error, network, watch.Elapsed.TotalMilliseconds);
            throw; // Preserve the original HRESULT and normal recovery path.
        }
    }
    internal void Failure(string phase, string method, Exception error, Guid? network = null, double? elapsedMs = null, string state = "error")
    {
        object? detail = null;
        // Capture first. Even writing a log can indirectly invoke Windows APIs.
        try { detail = captureFailure?.Invoke(error); }
        catch (Exception captureError) { detail = new { capture_hresult = $"0x{captureError.HResult:X8}" }; }
        Record(phase, method, state, network, $"0x{error.GetBaseException().HResult:X8}",
            error.GetBaseException().GetType().FullName, elapsedMs, detail);
    }
    internal void Observe(string phase, Action observe)
    {
        try { observe(); Record(phase, "snapshot", "complete"); }
        catch (Exception error)
        {
            Failure(phase, "snapshot", error, state: "unavailable");
        }
    }
    internal void State(string phase, Guid network, bool enabled, int? actualRole) =>
        Record(phase, "SharingState", "observed", network,
            value: $"enabled={enabled.ToString().ToLowerInvariant()}; role={Role(actualRole)}");
    internal void Record(string phase, string method, string state, Guid? network = null,
        string? error = null, string? value = null, double? elapsedMs = null, object? detail = null)
    {
        if (failuresOnly && state is not ("error" or "unavailable")) return;
        try
        {
            append(JsonSerializer.Serialize(new
            {
                schema = 2, time = DateTimeOffset.Now.ToString("O"), pid = Environment.ProcessId,
                thread = Environment.CurrentManagedThreadId, operation = Operation, target = target.ToString("D"),
                requested_role = Role(role), phase, method, state, network = network?.ToString("D"),
                hresult = error, value, detail, elapsed_ms = elapsedMs.HasValue ? Math.Round(elapsedMs.Value, 3) : (double?)null
            }, Json));
        }
        catch { /* Logging must not alter ICS, the returned error or cleanup. */ }
    }
    private static string Role(int? value) => value switch { null => "disabled", 0 => "public", 1 => "private", _ => "unknown" };
}

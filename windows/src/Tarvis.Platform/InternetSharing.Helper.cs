using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Platform;

public sealed class InternetSharingException(string operation, int windowsError, bool timedOut = false)
    : IOException("Windows Internet Connection Sharing request failed")
{
    public string Operation { get; } = operation;
    public int WindowsError { get; } = windowsError;
    public bool TimedOut { get; } = timedOut;
}

public static partial class InternetSharing
{
    private sealed record IcsCommand(string Operation, Guid Network, int? Role, string? TraceId = null);
    private sealed record IcsReply(bool Ok, SharingConnection[] Connections, int Error = 0, bool? HotspotTimeout = null);
    private static readonly SemaphoreSlim helperGate = new(1, 1);
    private static Process? helper;
    private static bool helperSingleThreaded;
    private static ProcessJob? helperJob;
    private static IReadOnlyList<SharingConnection>? cached;
    private static long cachedAt;

    public static IReadOnlyList<SharingConnection> Read(bool fresh = false)
    {
        if (!fresh && cached is { } latest && Environment.TickCount64 - cachedAt < 1500) return latest;
        var result = CallAsync(new("read", Guid.Empty, null)).GetAwaiter().GetResult();
        cached = result.Connections; cachedAt = Environment.TickCount64; return result.Connections;
    }
    public static void SetRole(Guid network, int? role, bool singleThreaded = false)
    {
        if (network == Guid.Empty || role is not (null or 0 or 1)) throw new ArgumentException("Invalid sharing role");
        cached = null;
        _ = CallAsync(new(singleThreaded ? "set-sta" : "set", network, role)).GetAwaiter().GetResult();
    }
    internal static bool HotspotTimeout(bool? enabled = null)
    {
        try
        {
            return CallAsync(new(enabled switch { true => "timeout-enable", false => "timeout-disable", _ => "timeout-read" }, Guid.Empty, null))
                .GetAwaiter().GetResult().HotspotTimeout ?? throw new IOException("Missing hotspot timeout result");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or NotSupportedException or System.Runtime.InteropServices.COMException)
        { throw new IOException("Hotspot power setting unavailable", error); }
    }
    // One small persistent helper keeps COM out of the transport/UI process.
    // A stuck Windows RPC is bounded; terminating the helper leaves the durable
    // lease and deny filters intact. No repeated process creation on each poll.
    private static async Task<IcsReply> CallAsync(IcsCommand command)
    {
        await helperGate.WaitAsync().ConfigureAwait(false);
        var trace = IcsComTrace.Start(command.Network, command.Role, "helper-" + command.Operation, failuresOnly: command.Operation == "read");
        command = command with { TraceId = trace?.Operation };
        var watch = Stopwatch.StartNew();
        string stage = "start-helper";
        try
        {
            bool singleThreaded = command.Operation == "set-sta";
            if (helper == null || helper.HasExited || helperSingleThreaded != singleThreaded)
            {
                StopHelper();
                string executable = Path.Combine(AppContext.BaseDirectory, "Tarvis.Service.exe");
                if (!File.Exists(executable)) executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "service", "Tarvis.Service.exe"));
                if (!File.Exists(executable)) throw new FileNotFoundException("ICS helper unavailable");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
                helperSingleThreaded = singleThreaded;
                start.ArgumentList.Add(singleThreaded ? "--sharing-ics-sta" : "--sharing-ics");
                helperJob = new(); helper = Process.Start(start) ?? throw new IOException("ICS helper unavailable");
                helperJob.Assign(helper);
                trace?.Record("helper-rpc", stage, "started", value: $"pid={helper.Id}");
                _ = helper.StandardError.ReadToEndAsync(); // Helper emits no external error text.
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(command.Operation is "set" or "set-sta" ? 10 : 3));
            stage = "send-command";
            await helper.StandardInput.WriteLineAsync(JsonSerializer.Serialize(command, PipeProtocol.Json).AsMemory(), timeout.Token).ConfigureAwait(false);
            await helper.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            stage = "wait-response";
            string response = await helper.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new IOException("ICS helper stopped");
            if (Encoding.UTF8.GetByteCount(response) > 65536) throw new IOException("ICS helper response too large");
            stage = "validate-response";
            IcsReply result;
            try { result = JsonSerializer.Deserialize<IcsReply>(response, PipeProtocol.Json) ?? throw new IOException("ICS helper response invalid"); }
            catch (JsonException error) { throw new IOException("ICS helper response invalid", error); }
            if (!result.Ok)
            {
                trace?.Record("helper-rpc", "remote-error", "error", error: $"0x{result.Error:X8}", elapsedMs: watch.Elapsed.TotalMilliseconds);
                throw new InternetSharingException(command.Operation, result.Error);
            }
            if (result.Connections == null || result.Connections.Length > 128 || result.Connections.Any(value => value == null || value.Id == Guid.Empty || value.Name == null || value.Name.Length > 256 ||
                value.Role is not (null or 0 or 1) || value.Enabled != value.Role.HasValue)) throw new IOException("ICS request failed");
            trace?.Record("helper-rpc", "response", "ok", elapsedMs: watch.Elapsed.TotalMilliseconds);
            return result;
        }
        catch (OperationCanceledException error)
        {
            trace?.Failure("helper-rpc", stage, error, elapsedMs: watch.Elapsed.TotalMilliseconds);
            trace?.Record("helper-rpc", "timeout", "error", error: "0x800705B4");
            if (command.Operation is "set" or "set-sta") IcsContextTrace.Schedule(trace?.Operation);
            StopHelper(); throw new InternetSharingException(command.Operation, unchecked((int)0x800705B4), timedOut: true);
        }
        catch (Exception error)
        {
            trace?.Failure("helper-rpc", stage, error, elapsedMs: watch.Elapsed.TotalMilliseconds);
            if (command.Operation is "set" or "set-sta") IcsContextTrace.Schedule(trace?.Operation);
            StopHelper(); throw;
        }
        finally { helperGate.Release(); }
    }
    private static void StopHelper()
    {
        cached = null;
        helperJob?.Dispose(); helperJob = null;
        if (helper != null)
        {
            try { if (!helper.HasExited) helper.Kill(true); } catch (InvalidOperationException) { }
            helper.Dispose(); helper = null;
        }
    }
    public static void DisposeHelper()
    {
        helperGate.Wait(); try { StopHelper(); } finally { helperGate.Release(); }
    }
    public static int RunHelper(bool singleThreaded = false)
    {
        IcsComTrace.HelperStarted();
        Console.InputEncoding = new UTF8Encoding(false, true); Console.OutputEncoding = new UTF8Encoding(false);
        IcsComTrace? trace = null;
        try
        {
            trace = IcsComTrace.Start(Guid.Empty, null, "helper-security");
            using var security = IcsComSecurity.Initialize(singleThreaded);
            trace?.Record("helper", "CoInitializeSecurity", "ok",
                value: (singleThreaded ? "STA; " : "MTA; ") + "packet-privacy; impersonate; local-system-service-admin-only");
            while (ReadCommand() is { } line)
            {
                var command = JsonSerializer.Deserialize<IcsCommand>(line, PipeProtocol.Json) ?? throw new IOException();
                if (command.TraceId != null && !Guid.TryParseExact(command.TraceId, "N", out _)) throw new IOException();
                trace = IcsComTrace.Start(command.Network, command.Role, command.Operation, command.TraceId, failuresOnly: command.Operation == "read");
                SharingConnection[] connections;
                bool? hotspotTimeout = null;
                if (command.Operation == "read" && command.Network == Guid.Empty && command.Role == null)
                    connections = ReadDirect(trace, "read").Where(value => value.Enabled).ToArray();
                else if ((command.Operation == "set" && !singleThreaded || command.Operation == "set-sta" && singleThreaded) && command.Network != Guid.Empty && command.Role is null or 0 or 1)
                { SetRoleDirect(command.Network, command.Role, trace); connections = []; }
                else if (command.Network == Guid.Empty && command.Role == null && command.Operation is "timeout-read" or "timeout-enable" or "timeout-disable")
                {
                    hotspotTimeout = HotspotPowerSettings.Invoke(command.Operation switch { "timeout-enable" => true, "timeout-disable" => false, _ => null });
                    trace?.Record("hotspot-power", command.Operation, "ok", value: hotspotTimeout.Value ? "enabled" : "disabled");
                    connections = [];
                }
                else throw new IOException();
                if (connections.Length > 128 || connections.Any(value => value.Name.Length > 256)) throw new IOException();
                string response = JsonSerializer.Serialize(new IcsReply(true, connections, HotspotTimeout: hotspotTimeout), PipeProtocol.Json);
                if (Encoding.UTF8.GetByteCount(response) > 65536) throw new IOException();
                Console.WriteLine(response); Console.Out.Flush();
            }
            return 0;
        }
        // Numeric system errors are safe to diagnose. Never transmit arbitrary
        // exception messages, paths, network names or COM response text.
        catch (Exception error)
        {
            trace?.Failure("helper", "command", error);
            Console.WriteLine(JsonSerializer.Serialize(new IcsReply(false, [], error.GetBaseException().HResult), PipeProtocol.Json));
            Console.Out.Flush(); return 1;
        }
    }
    private static string? ReadCommand()
    {
        var line = new StringBuilder();
        for (int value; (value = Console.In.Read()) != -1;)
        {
            if (value == '\n') return line.ToString();
            if (line.Length >= 1024) throw new IOException();
            if (value != '\r') line.Append((char)value);
        }
        if (line.Length > 0) throw new IOException();
        return null;
    }
}

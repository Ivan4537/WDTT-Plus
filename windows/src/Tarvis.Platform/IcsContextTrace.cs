using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

namespace Tarvis.Platform;

// An isolated read-only collector: a slow event provider cannot hold the VPN
// gate or obscure the first COM failure. Never changes services or log settings.
public static class IcsContextTrace
{
    private static int collecting;
    internal static void Schedule(string? operation)
    {
        if (!IcsComTrace.Enabled || !Guid.TryParseExact(operation, "N", out _) || Interlocked.CompareExchange(ref collecting, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            var trace = IcsComTrace.Start(Guid.Empty, null, "context-process", operation);
            try
            {
                string executable = Path.Combine(AppContext.BaseDirectory, "Tarvis.Service.exe");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add("--sharing-ics-context"); start.ArgumentList.Add(operation!);
                using var job = new ProcessJob();
                using var child = Process.Start(start) ?? throw new IOException("ICS diagnostic helper unavailable");
                job.Assign(child);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    trace?.Record("context", "deadline", "error", value: "20 seconds; partial context retained");
                    child.Kill(true); return;
                }
                trace?.Record("context", "exit", child.ExitCode == 0 ? "ok" : "error", value: child.ExitCode.ToString());
            }
            catch (Exception error) { trace?.Failure("context", "collector", error); }
            finally { Interlocked.Exchange(ref collecting, 0); }
        });
    }

    public static int Run(string operation)
    {
        if (!IcsComTrace.Enabled || !Guid.TryParseExact(operation, "N", out _)) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem) return 2;
        var trace = IcsComTrace.Start(Guid.Empty, null, "context", operation)!;
        trace.Record("context", "os", "observed", value: Environment.OSVersion.VersionString);
        trace.Observe("context-networks", () =>
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Take(64))
                trace.Observe("context-network", () =>
                {
                    var ip = nic.GetIPProperties();
                    trace.Record("context", "adapter", "observed", Guid.TryParse(nic.Id, out var id) ? id : null,
                        detail: new { status = nic.OperationalStatus.ToString(), type = nic.NetworkInterfaceType.ToString(),
                            index = nic.Supports(NetworkInterfaceComponent.IPv4) ? ip.GetIPv4Properties()?.Index : null,
                            addresses = ip.UnicastAddresses.Take(16).Select(a => new { address = a.Address.ToString(), prefix = a.PrefixLength }).ToArray(),
                            dns = ip.DnsAddresses.Take(8).Select(a => a.ToString()).ToArray(),
                            gateways = ip.GatewayAddresses.Take(8).Select(a => a.Address.ToString()).ToArray() });
                });
        });
        foreach (string name in new[] { "SharedAccess", "icssvc", "hns", "BFE", "MpsSvc", "Netman", "NlaSvc", "Wcmsvc", "WlanSvc", "EventSystem", "RpcSs", "Tarvis.Service" })
            trace.Observe("context-service", () =>
            {
                using var service = new ServiceController(name);
                trace.Record("context", "service", "observed", detail: new { name, status = service.Status.ToString(), start = service.StartType.ToString() });
            });
        foreach (string path in new[] { @"SOFTWARE\Policies\Microsoft\Windows\Network Connections", @"SOFTWARE\Policies\Microsoft\Windows\WcmSvc\GroupPolicy" })
            trace.Observe("context-policy", () =>
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                foreach (string name in new[] { "NC_ShowSharedAccessUI", "NC_PersonalFirewallConfig", "NC_AllowNetBridge_NLA", "fBlockNonDomain", "fMinimizeConnections" })
                    if (key?.GetValue(name) is int value)
                        trace.Record("context", "policy", "observed", detail: new { name, value });
            });
        // Only bounded recent records; do not enable disabled channels. Local
        // system text can name software/adapters, but no profile is ever read.
        foreach (string channel in new[] { "System", "Microsoft-Windows-Host-Network-Service-Admin", "Microsoft-Windows-WinNat/Operational", "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall" })
            trace.Observe("context-events", () =>
            {
                string filter = channel == "System"
                    ? "*[System[TimeCreated[timediff(@SystemTime) <= 180000] and (Level=1 or Level=2 or Level=3 or Provider[@Name='Microsoft-Windows-SharedAccess_NAT'] or Provider[@Name='Microsoft-Windows-WFP'])]]"
                    : "*[System[TimeCreated[timediff(@SystemTime) <= 180000]]]";
                using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, filter) { ReverseDirection = true });
                for (int i = 0; i < 32; i++)
                {
                    using var item = reader.ReadEvent(TimeSpan.FromMilliseconds(750));
                    if (item == null) break;
                    string? message = null;
                    try { message = IcsErrorDetails.Clean(item.FormatDescription()); } catch { }
                    trace.Record("context", "windows-event", "observed", detail: new { channel, provider = item.ProviderName,
                        id = item.Id, record_id = item.RecordId, time = item.TimeCreated?.ToUniversalTime().ToString("O"),
                        level = item.Level, process = item.ProcessId, thread = item.ThreadId, message,
                        values = item.Properties.Take(16).Select(p => p.Value is string text ? IcsErrorDetails.Clean(text) :
                            p.Value is int or uint or long or ulong or Guid ? p.Value.ToString() : null).ToArray() });
                }
            });
        trace.Record("context", "collection", "complete");
        return 0;
    }
}

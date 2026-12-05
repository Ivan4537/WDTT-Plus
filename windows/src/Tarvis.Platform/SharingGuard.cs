using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class SharingGuard
{
    // Called by MSI after the service has stopped and recovered its lease.
    // The helper refuses cleanup while any protection still uses the layer.
    public static Task CleanupEmptyAsync() => ApplyAsync(Guid.Empty, 0, [], release: true);

    public static async Task ApplyAsync(Guid network, uint vpnIndex, string[] subnets, bool release = false, bool mobile = false, bool useHostVpn = false)
    {
        var trace = IcsComTrace.Start(network, null, "forwarding-guard");
        trace?.Record("guard", "parameters", "observed", detail: new { vpnIndex, subnets, release });
        try { await ApplyCoreAsync(network, vpnIndex, subnets, release, mobile, useHostVpn, trace); trace?.Record("guard", "complete", "ok"); }
        catch (Exception error) { trace?.Failure("guard", "apply", error); IcsContextTrace.Schedule(trace?.Operation); throw; }
    }
    private static async Task ApplyCoreAsync(Guid network, uint vpnIndex, string[] subnets, bool release, bool mobile, bool useHostVpn, IcsComTrace? trace)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "tarvis-client.exe");
        string expected = (await File.ReadAllTextAsync(executable + ".sha256")).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        using var binary = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (expected.Length != 64 || !Convert.ToHexString(await SHA256.HashDataAsync(binary)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new VpnSharingException("sharing_guard_failed");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
        start.ArgumentList.Add("--sharing-guard");
        using var child = Process.Start(start) ?? throw new VpnSharingException("sharing_guard_failed");
        // Bounded typed stdin; no profile passwords, arbitrary executable or firewall action.
        string body = useHostVpn
            ? JsonSerializer.Serialize(new { @interface = network.ToString("D"), vpn_index = vpnIndex, subnets, release, mobile, host_vpn = true })
            : mobile
            ? JsonSerializer.Serialize(new { @interface = network.ToString("D"), vpn_index = vpnIndex, subnets, release, mobile = true })
            : JsonSerializer.Serialize(new { @interface = network.ToString("D"), vpn_index = vpnIndex, subnets, release });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = child.StandardOutput.ReadToEndAsync(); var errors = child.StandardError.ReadToEndAsync();
        try
        {
            await child.StandardInput.WriteAsync(body.AsMemory(), deadline.Token); child.StandardInput.Close();
            await child.WaitForExitAsync(deadline.Token);
            string response = await output;
            string diagnostic = await errors;
            trace?.Record("guard", "process-exit", child.ExitCode == 0 ? "observed" : "error",
                detail: new { code = child.ExitCode, response = IcsErrorDetails.Clean(response), stderr = IcsErrorDetails.Clean(diagnostic) });
            if (child.ExitCode != 0 || response.Trim() != "SHARING_GUARD_V1|ok") throw new VpnSharingException("sharing_guard_failed");
        }
        catch { if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); } throw; }
    }
}

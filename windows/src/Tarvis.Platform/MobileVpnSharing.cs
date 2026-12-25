using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;
using Windows.Networking.NetworkOperators;
using Windows.Devices.Radios;

namespace Tarvis.Platform;

// The service serializes ownership changes. The hotspot is created from Wintun's
// connection profile; Windows owns DHCP/NAT and the user's access point settings.
public sealed class MobileVpnSharing
{
    private sealed record Binding(Guid Network, string Address, string Cidr);
    private static readonly TimeSpan NetworkReadyTimeout = TimeSpan.FromSeconds(55);
    private static readonly Guid Tunnel = new(VpnSharingPolicy.TunnelInterface);
    private static string Journal => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tarvis-VpnSharing", "mobile.json");
    private NetworkOperatorTetheringManager? manager;
    private Binding? binding;
    private bool started, ownsPower, includesHost, fullHostRouting;
    private uint tunnelIndex;
    private readonly Guid powerOwner = Guid.NewGuid();
    private string identity = "";
    private CancellationTokenSource? pending;
    private volatile VpnSharingSnapshot? snapshot;
    public VpnSharingSnapshot? Snapshot => snapshot;

    public void Preparing(bool useHostVpn)
    {
        if (binding == null && !started)
            snapshot = new(Guid.NewGuid(), "preparing", VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows", "", "waiting_vpn", useHostVpn);
    }
    private void Phase(string code)
    {
        if (snapshot is { State: "preparing" } current) snapshot = current with { Code = code };
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetBestInterface(uint address, out uint index);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint Type, State, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint OpenService(nint manager, string service, uint access);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(nint service, int informationLevel,
        out ServiceStatusProcess status, int size, out int needed);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);

    private static uint RunningIcsProcess()
    {
        const uint connect = 0x0001, queryStatus = 0x0004;
        nint scm = OpenSCManager(null, null, connect);
        if (scm == 0) return 0;
        try
        {
            nint service = OpenService(scm, "SharedAccess", queryStatus);
            if (service == 0) return 0;
            try
            {
                return QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<ServiceStatusProcess>(), out _) &&
                    status.State == (uint)ServiceControllerStatus.Running ? status.ProcessId : 0;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static bool IsWifiDirect(string selection) => Guid.TryParse(selection, out var id) &&
        SharingAddress.Find(id) is { NetworkInterfaceType: NetworkInterfaceType.Wireless80211 } nic &&
        nic.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase);

    private static bool LocalRoute(string cidr, uint index)
    {
        var parts = cidr.Split('/');
        uint network = BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(parts[0]).GetAddressBytes());
        uint mask = uint.MaxValue << (32 - int.Parse(parts[1]));
        bool OnInterface(uint host)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, host);
            return GetBestInterface(BitConverter.ToUInt32(bytes), out var chosen) == 0 && chosen == index;
        }
        return OnInterface((network & mask) + 2) && OnInterface((network | ~mask) - 1);
    }

    private static (Binding? Network, bool Routed) ReadBinding(Guid? selected)
    {
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners()
            .Where(endpoint => endpoint.Port == 67).Select(endpoint => endpoint.Address).ToHashSet();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 ||
                !Guid.TryParse(nic.Id, out var id) || selected.HasValue && id != selected) continue;
            var props = nic.GetIPProperties();
            if (props.GatewayAddresses.Any(value => value.Address.AddressFamily == AddressFamily.InterNetwork && !value.Address.Equals(IPAddress.Any))) continue;
            foreach (var entry in props.UnicastAddresses)
            {
                if (entry.Address.AddressFamily != AddressFamily.InterNetwork || entry.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred ||
                    entry.PrefixLength is < 24 or > 30 || !ProxyNetworking.PrivateAddress(entry.Address.ToString()) || !listeners.Contains(entry.Address)) continue;
                string cidr = ProxyNetworking.RestrictedCidr(entry.Address.ToString(), entry.PrefixLength);
                var network = new Binding(id, entry.Address.ToString(), cidr);
                return (network, LocalRoute(cidr, (uint)props.GetIPv4Properties().Index));
            }
        }
        return (null, false);
    }

    private static async Task<RadioState?> SingleWifiStateAsync(CancellationToken token)
    {
        try
        {
            var radios = (await Radio.GetRadiosAsync().AsTask(token)).Where(radio => radio.Kind == RadioKind.WiFi).ToArray();
            return radios.Length == 1 ? radios[0].State : null;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { return null; }
    }

    public void CancelPending()
    {
        try { Volatile.Read(ref pending)?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public async Task StartAsync(uint index, Guid? selected, bool useHostVpn, bool fullHost, Func<CancellationToken, Task> activateHost)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(useHostVpn ? 115 : 90));
        Volatile.Write(ref pending, timeout);
        try { await Task.Run(() => StartInMtaAsync(index, selected, useHostVpn, fullHost, activateHost, timeout.Token)); }
        finally { Interlocked.CompareExchange(ref pending, null, timeout); }
    }

    private async Task StartInMtaAsync(uint index, Guid? selected, bool useHostVpn, bool fullHost, Func<CancellationToken, Task> activateHost, CancellationToken token)
    {
        if (binding != null || started || File.Exists(Journal) || VpnSharingLease.HasJournal)
            throw new VpnSharingException("sharing_state_unconfirmed");
        includesHost = useHostVpn;
        fullHostRouting = fullHost;
        Preparing(includesHost);
        Phase("starting_hotspot");
        if (SharingAddress.Find(Tunnel)?.GetIPProperties().GetIPv4Properties()?.Index != index)
            throw new VpnSharingException("sharing_tunnel_missing");
        bool radioWasOff = await SingleWifiStateAsync(token) == RadioState.Off;
        if (radioWasOff) await MobileHotspot.PrepareWifiAsync(Tunnel);
        tunnelIndex = index;
        var owned = MobileHotspot.VpnManager();
        // A running access point does not prove that Wintun is its source.
        // Connecting a mobile-sharing profile explicitly transfers the point
        // to TARVIS: stop once, confirm Off, then start from the VPN profile.
        // Never change its SSID/password or accept AlreadyOn as a successful
        // source change. Ordinary wired ICS is left for explicit recovery.
        var settling = Stopwatch.StartNew();
        while (owned.TetheringOperationalState == TetheringOperationalState.InTransition && settling.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(500, token);
        if (owned.TetheringOperationalState == TetheringOperationalState.On)
        {
            Phase("switching_hotspot");
            token.ThrowIfCancellationRequested();
            var stopped = await HotspotStop.RunAsync(() => owned.TetheringOperationalState.ToString(),
                async () => (await owned.StopTetheringAsync().AsTask(token)).Status.ToString());
            if (stopped.State != "Off") throw new VpnSharingException("sharing_hotspot_running");
            token.ThrowIfCancellationRequested();
        }
        // Windows may release the previous ICS roles after reporting Off.
        // Only wait; disabling unrelated sharing connections is not safe.
        settling.Restart();
        while (owned.TetheringOperationalState == TetheringOperationalState.Off &&
            (owned.ClientCount > 0 || InternetSharing.Read(fresh: true).Any(value => value.Enabled)) && settling.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(500, token);
        string state = owned.TetheringOperationalState.ToString();
        bool hasClients = owned.ClientCount > 0;
        string issue = VpnSharingPolicy.MobileStartIssue(state, hasClients,
            state == "Off" && !hasClients && InternetSharing.Read(fresh: true).Any(value => value.Enabled));
        if (issue.Length > 0) throw new VpnSharingException(issue);
        var leaseId = Guid.NewGuid();
        snapshot = new(leaseId, "preparing", VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows", "", "starting_hotspot", includesHost);
        token.ThrowIfCancellationRequested();
        manager = owned;
        identity = MobileHotspot.Identity(owned, Tunnel);
        // Windows may complete a start after a timeout. Retain the manager
        // until stop has confirmed Off, including the cancellation path.
        started = true;
        HotspotPowerLease.Begin(powerOwner);
        ownsPower = true;
        Task<HotspotStartResult> StartOnce() => HotspotStart.RunAsync(
            () => owned.TetheringOperationalState.ToString(),
            async () => (await owned.StartTetheringAsync().AsTask(token)).Status.ToString(),
            cancellationToken: token);
        var result = await StartOnce();
        if (result.State == "Off" && radioWasOff && await SingleWifiStateAsync(token) == RadioState.On &&
            !InternetSharing.Read(fresh: true).Any(value => value.Enabled))
        {
            token.ThrowIfCancellationRequested();
            result = await StartOnce();
        }
        if (result.State != "On" || !result.StartedByUs)
        {
            throw new MobileHotspotException("Windows: " + result.Status, HotspotFailure.OperationCode(result.Status));
        }
        Phase("checking_network");
        var watch = Stopwatch.StartNew();
        uint icsProcess = RunningIcsProcess();
        TimeSpan? stable = null;
        bool wrongRoute = false, retried = false;
        while (watch.Elapsed < NetworkReadyTimeout)
        {
            token.ThrowIfCancellationRequested();
            var hotspotState = owned.TetheringOperationalState;
            if (hotspotState == TetheringOperationalState.Off && icsProcess != 0)
            {
                uint runningProcess = RunningIcsProcess();
                var recovery = HotspotStart.AfterIcsRestart("Off", icsProcess, runningProcess,
                    binding != null, retried, NetworkReadyTimeout - watch.Elapsed);
                if (recovery == HotspotRecovery.Failed) throw new VpnSharingException("sharing_hotspot_ics_restarted");
                if (recovery == HotspotRecovery.Retry && owned.TetheringOperationalState == TetheringOperationalState.Off)
                {
                    // The old point is off. A concurrent start belongs to its own caller.
                    started = false;
                    manager = null;
                    owned = await RestartAfterIcsRecoveryAsync(identity, index, token, watch);
                    icsProcess = runningProcess;
                    retried = true;
                    stable = null;
                    Phase("checking_network");
                    continue;
                }
            }
            var (current, routed) = ReadBinding(selected);
            wrongRoute = current != null && !routed;
            if (current != null && binding == null)
            {
                if (Conflicts(current)) throw new VpnSharingException("sharing_subnet_conflict");
                VpnSharingLease.ProtectDirectory();
                File.WriteAllText(Journal + ".tmp", JsonSerializer.Serialize(current));
                File.Move(Journal + ".tmp", Journal, false);
                binding = current;
                await SharingGuard.ApplyAsync(current.Network, index, [current.Cidr], mobile: true, useHostVpn: includesHost);
            }
            if (current != null && current == binding && routed && OtherVpnDetector.HasMobileDefault(index) && owned.TetheringOperationalState == TetheringOperationalState.On)
            {
                stable ??= watch.Elapsed;
                if (watch.Elapsed - stable.Value >= TimeSpan.FromSeconds(10))
                {
                    if (includesHost)
                    {
                        Phase("checking_host");
                        token.ThrowIfCancellationRequested();
                        await activateHost(token);
                        if (!OtherVpnDetector.HasMobileDefault(index, true, fullHostRouting) || ReadBinding(selected) != (current, true) ||
                            owned.TetheringOperationalState != TetheringOperationalState.On)
                            throw new VpnSharingException("sharing_mobile_route");
                    }
                    snapshot = new(leaseId, "ready", VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows", current.Address, "", includesHost);
                    return;
                }
            }
            else stable = null;
            await Task.Delay(600, token);
        }
        throw new VpnSharingException(wrongRoute ? "sharing_mobile_route" : "sharing_mobile_dhcp");
    }

    private async Task<NetworkOperatorTetheringManager> RestartAfterIcsRecoveryAsync(string expectedIdentity,
        uint index, CancellationToken token, Stopwatch watch)
    {
        token.ThrowIfCancellationRequested();
        var replacement = MobileHotspot.VpnManager();
        if (NetworkReadyTimeout - watch.Elapsed < TimeSpan.FromSeconds(20))
            throw new VpnSharingException("sharing_hotspot_ics_restarted");

        Phase("retrying_hotspot");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        HotspotStartResult result;
        try
        {
            result = await HotspotStart.RunAsync(() => replacement.TetheringOperationalState.ToString(), async () =>
            {
                var state = replacement.TetheringOperationalState;
                bool hasClients = replacement.ClientCount > 0;
                string issue = VpnSharingPolicy.MobileStartIssue(state.ToString(), hasClients,
                    state == TetheringOperationalState.Off && !hasClients && InternetSharing.Read(fresh: true).Any(role => role.Enabled));
                if (issue.Length > 0) throw new VpnSharingException(issue);
                if (MobileHotspot.Identity(replacement, Tunnel) != expectedIdentity)
                    throw new VpnSharingException("sharing_changed");
                // Before binding, the forwarding guard has not installed the
                // mobile default route yet. Validate it in the normal readiness
                // loop after ApplyAsync, just as on the initial start.
                if (SharingAddress.Find(Tunnel)?.GetIPProperties().GetIPv4Properties()?.Index != index)
                    throw new VpnSharingException("sharing_tunnel_missing");
                deadline.Token.ThrowIfCancellationRequested();
                manager = replacement;
                started = true;
                return (await replacement.StartTetheringAsync().AsTask(deadline.Token)).Status.ToString();
            }, settleTimeout: TimeSpan.FromSeconds(8), cancellationToken: deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new VpnSharingException("sharing_hotspot_ics_restarted");
        }
        if (result.State == "On" && result.StartedByUs) return replacement;
        if (result.Status is "AlreadyOn" or "OperationInProgress")
        {
            manager = null;
            started = false;
            throw new VpnSharingException(result.Status == "AlreadyOn" ? "sharing_hotspot_running" : "sharing_hotspot_busy");
        }
        string code = HotspotFailure.OperationCode(result.Status);
        throw new VpnSharingException(code.Length > 0 ? code : "sharing_hotspot_ics_restarted");
    }

    private static bool Conflicts(Binding current) =>
        NetworkInterface.GetAllNetworkInterfaces().Any(nic => nic.OperationalStatus == OperationalStatus.Up &&
            Guid.TryParse(nic.Id, out var other) && other != current.Network &&
            nic.GetIPProperties().UnicastAddresses.Any(ip => ip.Address.AddressFamily == AddressFamily.InterNetwork &&
                VpnSharingPolicy.Contains(current.Cidr, ip.Address.ToString())));

    public bool HasSubnetConflict => started && snapshot?.State == "ready" && binding != null && Conflicts(binding);

    public bool Healthy() => !started || snapshot?.State != "ready" ||
        manager?.TetheringOperationalState == TetheringOperationalState.On &&
        binding != null && OtherVpnDetector.HasMobileDefault(tunnelIndex, includesHost, fullHostRouting) && ReadBinding(binding.Network) == (binding, true);

    public async Task RecoverAsync()
    {
        if (!File.Exists(Journal)) return;
        VpnSharingLease.ProtectDirectory();
        binding = JsonSerializer.Deserialize<Binding>(File.ReadAllText(Journal)) ?? throw new IOException("Invalid mobile hotspot journal");
        // A new service process cannot establish ownership of a running AP.
        // Retain a paused guard until the user explicitly releases it.
        await SharingGuard.ApplyAsync(binding.Network, 0, [binding.Cidr], mobile: true);
        snapshot = new(Guid.NewGuid(), "paused", VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows", binding.Address, "");
    }

    public async Task StopAsync(bool releaseRecovered = false)
    {
        try { await StopOwnedAsync(releaseRecovered); }
        catch
        {
            if (snapshot is { } current) snapshot = current with { State = "error", Code = "sharing_mobile_failed" };
            throw;
        }
        finally { if (ownsPower) { HotspotPowerLease.Restore(powerOwner); ownsPower = false; } }
    }

    private async Task StopOwnedAsync(bool releaseRecovered)
    {
        if (!started && binding == null) { snapshot = null; manager = null; return; }
        if (binding != null && !started && !releaseRecovered) return;
        if (started && snapshot is { } current) snapshot = current with { State = "preparing", Code = "stopping_hotspot" };
        if (started && manager != null && manager.TetheringOperationalState != TetheringOperationalState.Off)
        {
            if (MobileHotspot.Identity(manager, Tunnel) != identity || InternetSharing.Read(fresh: true).Any(role => role.Enabled && role.Role == 0 && role.Id != Tunnel))
            {
                if (binding != null)
                {
                    await SharingGuard.ApplyAsync(binding.Network, 0, [binding.Cidr], mobile: true);
                    snapshot = new(Guid.NewGuid(), "paused", VpnSharingPolicy.MobileHotspot, "Мобильный хот-спот Windows", binding.Address, "sharing_changed");
                }
                else snapshot = null;
                started = false; manager = null;
                return;
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var owned = manager;
            var result = await HotspotStop.RunAsync(() => owned.TetheringOperationalState.ToString(),
                async () => (await owned.StopTetheringAsync().AsTask(deadline.Token)).Status.ToString());
            if (result.State != "Off")
            {
                if (binding != null) await SharingGuard.ApplyAsync(binding.Network, 0, [binding.Cidr], mobile: true);
                throw new VpnSharingException("sharing_mobile_failed");
            }
        }
        started = false;
        if (binding != null)
        {
            await SharingGuard.ApplyAsync(binding.Network, 0, [binding.Cidr], release: true, mobile: true);
            File.Delete(Journal);
            binding = null;
        }
        manager = null;
        snapshot = null;
    }
}

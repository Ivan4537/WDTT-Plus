using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Platform;

public sealed class SharingLeaseData
{
    [JsonRequired] public int Format { get; set; } = 2;
    [JsonRequired] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonRequired] public Guid Network { get; set; }
    [JsonRequired] public string NetworkName { get; set; } = "";
    [JsonRequired] public string Address { get; set; } = "";
    [JsonRequired] public string[] Subnets { get; set; } = [];
    [JsonRequired] public SharingRole[] BeforeRoles { get; set; } = [];
    [JsonRequired] public SharingRole[] AppliedRoles { get; set; } = [];
    [JsonRequired] public SharingAddress BeforeAddress { get; set; } = null!;
    [JsonRequired] public SharingAddress AppliedAddress { get; set; } = null!;
    [JsonRequired] public bool Changing { get; set; }
    [JsonRequired] public bool Restoring { get; set; }
}

// Only the service calls this controller, under its transport gate. No changes
// to SharedAccess service policy, hotspot credentials or unrelated adapters.
public sealed class VpnSharingLease
{
    private SharingLeaseData? lease;
    private bool journalValid = true;
    private uint underlayIndex;
    private string guardBinding = "";
    public string FailureDetail { get; private set; } = "";
    private volatile VpnSharingSnapshot? snapshot;
    public VpnSharingSnapshot? Snapshot => snapshot;
    private readonly Guid powerOwner = Guid.NewGuid();
    public string HotspotPowerState => HotspotPowerLease.State;
    public void Preparing(Guid expected)
    {
        if (lease == null || lease.Id != expected) throw new VpnSharingException("sharing_changed");
        if (lease.Changing) throw new VpnSharingException("sharing_state_unconfirmed");
        Publish("preparing");
    }
    public static Task PrepareHotspotPowerAsync(Guid owner, bool enabled) => Task.Run(() =>
    {
        if (enabled) HotspotPowerLease.Begin(owner, TimeSpan.FromSeconds(90));
        else HotspotPowerLease.Restore(owner);
    });
    private static readonly Guid Tunnel = new(VpnSharingPolicy.TunnelInterface);
    private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tarvis-VpnSharing");
    private static string JournalPath => Path.Combine(DirectoryPath, "lease.json");
    public static bool HasJournal => File.Exists(JournalPath);
    private static SharingRole[] Roles() => InternetSharing.Read(fresh: true).Where(value => value.Enabled && value.Role.HasValue)
        .Select(value => new SharingRole(value.Id, value.Role!.Value)).OrderBy(value => value.Id).ToArray();
    private static bool SameRoles(IEnumerable<SharingRole> a, IEnumerable<SharingRole> b) => a.Where(value => value.Id != Tunnel).OrderBy(value => value.Id)
        .SequenceEqual(b.Where(value => value.Id != Tunnel).OrderBy(value => value.Id));
    private void Publish(string state, string code = "") => snapshot = lease == null ? null :
        new(lease.Id, state, lease.Network.ToString("D"), lease.NetworkName, lease.Address, code);
    internal static void ProtectDirectory()
    {
        for (var parent = new DirectoryInfo(DirectoryPath); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Sharing journal redirection");
        var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var directory = new DirectoryInfo(DirectoryPath);
        if (directory.Exists)
        {
            var current = directory.GetAccessControl();
            if (!TrustedOwner(current.GetOwner(typeof(SecurityIdentifier)))) throw new IOException("Untrusted sharing directory owner");
            foreach (FileSystemAccessRule rule in current.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !TrustedOwner(rule.IdentityReference) &&
                    (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0)
                    throw new IOException("Untrusted sharing directory permissions");
            directory.SetAccessControl(security);
        }
        else directory.Create(security);
        if (File.Exists(JournalPath) && (File.GetAttributes(JournalPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Sharing journal redirection");
        if (File.Exists(JournalPath) && !TrustedOwner(new FileInfo(JournalPath).GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("Untrusted sharing journal owner");
    }
    private static bool TrustedOwner(IdentityReference? owner) => owner is SecurityIdentifier sid &&
        (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    private void Save()
    {
        ProtectDirectory();
        string temporary = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(file, lease, PipeProtocol.Json); file.Flush(true); }
            File.Move(temporary, JournalPath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public async Task RecoverAsync()
    {
        HotspotPowerLease.Recover();
        if (!HasJournal) return;
        journalValid = false;
        ProtectDirectory();
        if (new FileInfo(JournalPath).Length is < 1 or > 65536) throw new IOException("Sharing journal invalid");
        lease = JsonSerializer.Deserialize<SharingLeaseData>(File.ReadAllBytes(JournalPath), PipeProtocol.Json) ?? throw new IOException("Sharing journal invalid");
        if (lease.Format is not (1 or 2) || lease.Id == Guid.Empty || lease.Network == Guid.Empty || lease.Network == Tunnel || lease.Subnets.Length is < 1 or > 8 ||
            lease.BeforeRoles.Length > 16 || lease.AppliedRoles.Length > 16 || lease.BeforeRoles.Concat(lease.AppliedRoles).Any(value => value.Id == Guid.Empty || value.Role is not (0 or 1)))
            throw new IOException("Sharing journal invalid");
        lease.BeforeAddress.Validate(); lease.AppliedAddress.Validate();
        journalValid = true;
        Publish("paused");
        await PauseAsync("journal-recovery");
    }
    public void Preflight(StartRequest request, Underlay? underlay)
    {
        if (!VpnSharingPolicy.Enabled(request)) return;
        var trace = IcsComTrace.Start(Guid.TryParse(request.Options.VpnSharingInterface, out var id) ? id : Guid.Empty, null, "preflight");
        try { PreflightCore(request, underlay); trace?.Record("preflight", "complete", "ok"); }
        catch (Exception error) { trace?.Failure("preflight", "validate-network", error); throw; }
    }
    private void PreflightCore(StartRequest request, Underlay? underlay)
    {
        if (!journalValid || lease == null && HasJournal) throw new VpnSharingException("sharing_guard_failed");
        VpnSharingPolicy.Validate(request);
        var id = new Guid(request.Options.VpnSharingInterface);
        if (lease != null && lease.Network != id) throw new VpnSharingException("sharing_other_network");
        var nic = SharingAddress.Find(id);
        bool upstream = nic != null && underlay != null && nic.GetIPProperties().GetIPv4Properties()?.Index == underlay.IPv4Index;
        if (lease?.Changing == true) throw new VpnSharingException("sharing_state_unconfirmed");
        bool owned = lease != null && OwnsCurrent();
        if (lease != null && !owned) throw new VpnSharingException("sharing_restore_conflict");
        // Disabling ICS can remove its IPv4 address. Only an unchanged owned
        // lease may resume that exact eligible adapter before ICS assigns it.
        VpnSharingPolicy.ValidateNetwork(ProxyNetworks.Find(id.ToString("D"), includeUnaddressed: owned), upstream, resumeOwnedNetwork: owned);
        _ = SharingAddress.Read(id, configuredOnly: lease?.Format != 1);
        if (Roles().Any(value => value.Role == 1 && value.Id != id)) throw new VpnSharingException("sharing_windows_other_network");
    }
    // Format 1 saved the raw Windows address list. Its link-local entries may be
    // manual, so compare that journal exactly as the writer did until release.
    private static SharingAddress ReadDownstream(SharingLeaseData data) =>
        SharingAddress.Read(data.Network, configuredOnly: data.Format >= 2);

    private bool OwnsCurrent()
    {
        if (lease == null || lease.Changing) return false;
        if (SharingAddress.Find(lease.Network) == null) return false;
        return SameRoles(Roles(), lease.AppliedRoles) && ReadDownstream(lease).Same(lease.AppliedAddress);
    }
    public async Task PrepareAsync(StartRequest request, Underlay underlay)
    {
        Preflight(request, underlay);
        if (!VpnSharingPolicy.Enabled(request)) return;
        underlayIndex = underlay.IPv4Index;
        if (lease == null)
        {
            var id = new Guid(request.Options.VpnSharingInterface);
            var network = ProxyNetworks.Find(id.ToString("D")) ?? throw new VpnSharingException("sharing_network_unavailable");
            var nic = SharingAddress.Find(id);
            if (nic?.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || nic.GetIPProperties().GetIPv4Properties() is not { } ipv4)
                throw new VpnSharingException("sharing_network_unavailable");
            var baseline = new SharingObservation(Roles(), SharingAddress.Read(id, configuredOnly: true));
            var subnets = baseline.InitialSubnets(id, network, ipv4.Index == underlayIndex);
            lease = new() { Network = id, NetworkName = network.Name, Address = network.Address, Subnets = subnets,
                BeforeAddress = baseline.Address, AppliedAddress = baseline.Address, BeforeRoles = baseline.Roles, AppliedRoles = baseline.Roles };
            Save(); // Ownership is durable before the first persistent filter or ICS mutation.
            await SharingGuard.ApplyAsync(lease.Network, 0, lease.Subnets);
        }
        Publish("preparing");
        await PauseAsync("prepare-connection"); Publish("preparing");
    }
    private IEnumerable<string> UpstreamAddresses()
    {
        var upstream = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(value =>
            value.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv4) && value.GetIPProperties().GetIPv4Properties()?.Index == underlayIndex);
        return upstream?.GetIPProperties().UnicastAddresses
            .Where(value => value.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(value => value.Address.ToString()).ToArray() ?? [];
    }

    public async Task UpdateUnderlayAsync(Underlay current)
    {
        underlayIndex = current.IPv4Index;
        if (lease == null || snapshot?.State != "ready") return;
        // The tunnel and ICS roles survive a rebind. A new uplink may now
        // overlap the private subnet even though neither role changed.
        if (SharingChange.Overlaps(lease.AppliedAddress, UpstreamAddresses()))
            await PauseForChangeAsync("sharing_subnet_conflict");
    }

    public async Task ActivateAsync(uint vpnIndex)
    {
        if (lease == null) return;
        string stage = "проверка адресов";
        var trace = IcsComTrace.Start(lease.Network, null, "activate-sharing");
        void Stage(string name)
        {
            stage = name;
            trace?.Record("activation", "stage", "begin", value: stage);
        }
        trace?.Record("activation", "lease", "observed", detail: new { lease.Id, lease.Network, vpnIndex, underlayIndex,
            lease.Changing, lease.Restoring, lease.BeforeRoles, lease.AppliedRoles, lease.BeforeAddress, lease.AppliedAddress });
        FailureDetail = "";
        try
        {
            if (!OwnsCurrent()) throw new VpnSharingException("sharing_changed");
            // Prevent idle shutdown while ICS is switching, rather than waiting
            // for the last step of activation. Keep it disabled after an ICS
            // failure while this VPN session remains active, so devices can
            // reconnect during a retry. Transport stop/release still restores it.
            if (SharingAddress.Find(lease.Network)?.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
                await Task.Run(() => HotspotPowerLease.Begin(powerOwner));
            var vpnAddress = SharingAddress.Read(Tunnel);
            // DNS protection precedes the public ICS role. The forwarding guard
            // always restricts the downstream to this exact VPN interface.
            Stage("защита DNS");
            await SharingGuard.ApplyAsync(lease.Network, 0, lease.Subnets);
            // Install active DNS restrictions before ICS can forward DNS.
            await SharingGuard.ApplyAsync(lease.Network, vpnIndex, lease.Subnets);
            Stage("источник раздачи Windows");
            await SharingTransition.SwitchPublicAsync(Tunnel, lease.Network, Roles,
                (network, role) => SetRoleAsync(network, role, allowCompatibility: network == Tunnel && role == 0));
            Stage("сеть устройств");
            await SetRoleAsync(lease.Network, 1, requireDownstreamAddress: true);
            Stage("проверка адресов");
            if (!SharingAddress.Read(Tunnel).Same(vpnAddress)) throw new VpnSharingException("sharing_vpn_changed");
            var current = ReadDownstream(lease);
            var binding = ProxyNetworks.Find(lease.Network.ToString("D")) ?? throw new IOException("Sharing network unavailable");
            var reserved = vpnAddress.Addresses.Select(value => value.Address).Concat(vpnAddress.Dns).Concat(UpstreamAddresses());
            if (SharingChange.Overlaps(current, reserved))
                throw new VpnSharingException("sharing_subnet_conflict");
            lease.Subnets = lease.Subnets.Concat(SharingObservation.PrivateSubnets(current)).Distinct().ToArray();
            if (lease.Subnets.Length > 8) throw new VpnSharingException("sharing_changed");
            Stage("защита маршрутов");
            await SharingGuard.ApplyAsync(lease.Network, vpnIndex, lease.Subnets);
            lease.AppliedRoles = Roles(); lease.AppliedAddress = current; lease.Address = binding.Address;
            if (!lease.AppliedRoles.Contains(new SharingRole(Tunnel, 0)) || !lease.AppliedRoles.Contains(new SharingRole(lease.Network, 1))) throw new IOException("ICS role mismatch");
            lease.Changing = false; Save(); Publish("ready");
            trace?.Record("activation", "complete", "ok");
        }
        catch (Exception error)
        {
            trace?.Failure("activation", stage, error);
            IcsContextTrace.Schedule(trace?.Operation);
            int number = error is InternetSharingException system ? system.WindowsError : error.GetBaseException().HResult;
            FailureDetail = $"Этап: {stage}; код Windows: 0x{number:X8}.";
            try { await PauseAsync("activation-failed"); trace?.Record("activation", "pause-after-failure", "ok"); }
            catch (Exception pauseError) { trace?.Failure("activation", "pause-after-failure", pauseError); Publish("error", "sharing_guard_failed"); }
            throw;
        }
    }
    private async Task SetRoleAsync(Guid network, int? role, bool allowCompatibility = false, bool requireDownstreamAddress = false)
    {
        if (!OwnsCurrent()) throw new VpnSharingException("sharing_restore_conflict");
        var trace = IcsComTrace.Start(network, role, "journaled-role-change");
        var before = Roles();
        var addressBefore = SharingAddress.Read(lease!.Network);
        var expected = before.Where(value => value.Id != network && !(role == 0 && value.Role == 0)).ToList();
        if (role != null) expected.Add(new(network, role.Value));
        trace?.Record("transition", "expected-roles", "observed", detail: new { before, expected });
        lease!.Changing = true; Save();
        try
        {
            try { InternetSharing.SetRole(network, role); }
            catch (InternetSharingException rejected) when (allowCompatibility && role == 0 && !rejected.TimedOut && rejected.WindowsError == unchecked((int)0x80040201))
            {
                // A different COM apartment is one bounded compatibility attempt,
                // only after proving that the rejected call changed nothing.
                // Never repeat a timeout or overwrite a partially applied role.
                if (!SharingTransition.CanRetryPublicInSta(rejected.WindowsError, rejected.TimedOut, role,
                    before, Roles(), addressBefore, SharingAddress.Read(lease.Network))) throw;
                trace?.Record("transition", "STA-compatibility", "begin", detail: new { before, addressBefore });
                InternetSharing.SetRole(network, role, singleThreaded: true);
                trace?.Record("transition", "STA-compatibility", "returned");
            }
            // ICS changes the private adapter asynchronously. Do not compare a
            // half-applied address with the saved state or publish false success.
            bool switchingPublic = role == 0 || role == null && before.Contains(new SharingRole(network, 0));
            var settled = await SharingTransition.WaitAsync(expected.ToArray(), switchingPublic ? lease.Network : null,
                Roles, () => ReadDownstream(lease), requireDownstreamAddress: requireDownstreamAddress);
            lease.AppliedRoles = settled.Roles; lease.AppliedAddress = settled.Address;
            lease.Changing = false; Save();
            trace?.Record("transition", "settled", "ok", detail: settled);
        }
        catch (Exception failure)
        {
            trace?.Failure("transition", "set-or-settle", failure);
            // A rejected call without side effects can be retried normally.
            try
            {
                if (failure is InternetSharingException { TimedOut: false } &&
                    SharingTransition.UnchangedAfterCall(before, Roles(), addressBefore, SharingAddress.Read(lease.Network)))
                { lease.Changing = false; Save(); trace?.Record("transition", "unchanged-after-failure", "observed"); }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException) { }
            throw;
        }
    }
    public void Failed(string code) { if (lease != null) Publish("error", lease.Changing ? "sharing_state_unconfirmed" : code); }
    public Task PauseAsync() => PauseAsync("transport-stop");
    public async Task PauseAsync(string reason)
    {
        // An idle profile (possibly in another Windows session) has no right
        // to restore a setting owned by the active machine sharing lease.
        if (lease == null) return;
        try { await PauseCoreAsync(reason); }
        finally
        {
            if (reason != "activation-failed" && !reason.StartsWith("monitor-", StringComparison.Ordinal))
                await Task.Run(() => HotspotPowerLease.Restore(powerOwner));
        }
    }
    private async Task PauseCoreAsync(string reason)
    {
        if (lease == null) return;
        var trace = IcsComTrace.Start(lease.Network, null, "pause-sharing");
        trace?.Record("pause", "reason", "observed", value: reason);
        // An unconfirmed RPC may still change Windows. Keep the installed forwarding
        // and DNS protection; cleanup must not race it with a second COM mutation.
        if (lease.Changing)
        {
            Publish("error", "sharing_state_unconfirmed");
            return;
        }
        trace?.Observe("pause-before", () => TraceState(trace, "before"));
        string previousError = snapshot is { State: "error" } ? snapshot.Code : "";
        // Retain the active DNS block until the ICS forwarder has been disabled.
        var roles = Roles();
        if (roles.Contains(new SharingRole(lease.Network, 1)) && OwnsCurrent())
        {
            await SetRoleAsync(lease.Network, null);
            roles = Roles();
        }
        if (roles.Contains(new SharingRole(Tunnel, 0)))
        {
            trace?.Record("pause", "disable-vpn-source", "begin", Tunnel, value: reason);
            if (OwnsCurrent()) await SetRoleAsync(Tunnel, null);
            else InternetSharing.SetRole(Tunnel, null);
        }
        else if (roles.Any(value => value.Role == 0 && value.Id != Tunnel) && roles.Contains(new SharingRole(lease.Network, 1)) && !OwnsCurrent())
        {
            // An external switch to ordinary ICS must not retain its local DNS
            // forwarder while we transition the protection to paused mode.
            InternetSharing.SetRole(lease.Network, null);
        }
        await SharingGuard.ApplyAsync(lease.Network, 0, lease.Subnets);
        guardBinding = GuardBinding();
        // Never adopt a foreign change as our new restore baseline.
        bool owned = OwnsCurrent();
        if (owned)
        { lease.AppliedRoles = Roles(); Save(); }
        string code = lease.Changing ? "sharing_state_unconfirmed" : !owned ? "sharing_restore_conflict" : previousError;
        Publish(code.Length > 0 ? "error" : "paused", code);
        trace?.Observe("pause-after", () => TraceState(trace, "after"));
    }
    public async Task ObserveAsync()
    {
        if (lease == null || lease.Changing || snapshot?.State == "preparing") return;
        if (snapshot?.State != "ready")
        {
            if (guardBinding != GuardBinding())
            {
                if (OwnsCurrent())
                {
                    // DHCP renewal or IPv6 address discovery does not change
                    // ownership. Rebind protection without replacing the status.
                    await SharingGuard.ApplyAsync(lease.Network, 0, lease.Subnets);
                    guardBinding = GuardBinding();
                }
                else await PauseForChangeAsync(ChangeReason(false) ?? "sharing_changed");
            }
            return;
        }
        await Task.Run(HotspotPowerLease.Observe);
        string? change = ChangeReason(true);
        if (change == null) return;
        await PauseForChangeAsync(change);
    }
    private string? ChangeReason(bool ready)
    {
        var network = SharingAddress.Find(lease!.Network);
        bool present = network != null, up = network?.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up;
        bool tunnelPresent = SharingAddress.Find(Tunnel) != null;
        SharingObservation? current = null;
        try { if (present && up) current = new(Roles(), ReadDownstream(lease)); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        { IcsComTrace.Start(lease.Network, null, "monitor-sharing")?.Failure("monitor", "read-state", error); }
        return SharingChange.Reason(Tunnel, lease.Network, new(lease.AppliedRoles, lease.AppliedAddress), current, present, up, tunnelPresent, ready);
    }
    private async Task PauseForChangeAsync(string code)
    {
        var trace = IcsComTrace.Start(lease!.Network, null, "monitor-sharing");
        trace?.Record("monitor", "change-reason", "observed", value: code);
        trace?.Observe("monitor-before-pause", () => TraceState(trace, "detected"));
        try { await PauseAsync("monitor-" + code); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            // Missing adapters or an unreadable ICS service can also prevent
            // cleanup. Keep the original observation and the persistent guard.
            trace?.Failure("monitor", "pause-after-change", error);
        }
        Publish("error", code);
    }
    private void TraceState(IcsComTrace trace, string phase)
    {
        if (lease == null) return;
        trace.Record("pause-" + phase, "lease", "observed", detail: new { lease.Id, lease.Network,
            lease.Changing, lease.Restoring, state = snapshot?.State, code = snapshot?.Code,
            lease.AppliedRoles, lease.AppliedAddress, expectedBinding = guardBinding });
        trace.Observe("pause-" + phase + "-roles", () => trace.Record("pause-" + phase, "current-roles", "observed", detail: Roles()));
        trace.Observe("pause-" + phase + "-address", () => trace.Record("pause-" + phase, "current-address", "observed", detail: SharingAddress.Read(lease.Network)));
        trace.Observe("pause-" + phase + "-binding", () => trace.Record("pause-" + phase, "current-binding", "observed", value: GuardBinding()));
        foreach (var id in new[] { Tunnel, lease.Network })
        {
            trace.Observe("pause-" + phase + "-interface", () =>
            {
                var nic = SharingAddress.Find(id);
                trace.Record("pause-" + phase, "interface", "observed", id, detail: new { present = nic != null,
                    index = nic?.GetIPProperties().GetIPv4Properties()?.Index, status = nic?.OperationalStatus.ToString() });
            });
        }
    }
    private string GuardBinding()
    {
        if (lease == null) return "";
        var nic = SharingAddress.Find(lease.Network);
        if (nic == null) return "missing";
        var properties = nic.GetIPProperties();
        return properties.GetIPv4Properties()?.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
            string.Join(',', properties.UnicastAddresses.Select(value => value.Address.ToString()).Order(StringComparer.Ordinal));
    }
    public async Task ReleaseAsync(Guid expected)
    {
        var trace = IcsComTrace.Start(lease?.Network ?? Guid.Empty, null, "restore-sharing");
        trace?.Record("restoration", "lease", "observed", detail: lease == null ? null : new { lease.Id, lease.Network,
            lease.Changing, lease.Restoring, lease.BeforeRoles, lease.AppliedRoles, lease.BeforeAddress, lease.AppliedAddress });
        try { await ReleaseCoreAsync(expected); trace?.Record("restoration", "complete", "ok"); }
        catch (Exception error) { trace?.Failure("restoration", "restore", error); IcsContextTrace.Schedule(trace?.Operation); throw; }
    }
    private async Task ReleaseCoreAsync(Guid expected)
    {
        if (lease == null || expected != lease.Id) throw new VpnSharingException("sharing_changed");
        // A timed-out COM change may still be completing inside Windows.
        // Only an explicit keep-settings choice may release that protection.
        if (lease.Changing) throw new VpnSharingException("sharing_state_unconfirmed");
        await SharingRestoration.RunAsync(IsOriginal, OwnsCurrent, () => PauseAsync("restore-original"), RestoreOriginalAsync, ReleaseProtectionAsync);
    }
    private bool IsOriginal() => lease != null && SharingAddress.Find(lease.Network) != null &&
        Roles().SequenceEqual(lease.BeforeRoles.OrderBy(value => value.Id)) && ReadDownstream(lease).Same(lease.BeforeAddress);
    private async Task RestoreOriginalAsync()
    {
        // The journal survives partial restoration. A retry may continue only
        // from one of our explicitly saved states, never overwrite foreign edits.
        lease!.Restoring = true; Save();
        foreach (var value in Roles())
            if (!lease.BeforeRoles.Contains(value))
            await SetRoleAsync(value.Id, null);
        foreach (var value in lease.BeforeRoles.OrderBy(value => value.Role))
            await SetRoleAsync(value.Id, value.Role);
        if (!lease.BeforeAddress.Same(ReadDownstream(lease)))
        {
            await lease.BeforeAddress.RestoreAsync(lease.Network);
            lease.AppliedAddress = ReadDownstream(lease); Save();
        }
    }
    public async Task ForgetAsync(Guid expected)
    {
        if (lease == null || expected != lease.Id) throw new VpnSharingException("sharing_changed");
        // Explicit user choice: retain external Windows changes, remove only
        // this lease's filters. The service has already stopped its transport.
        // Pausing ICS here could disable the user's current private role.
        await ReleaseProtectionAsync();
    }
    private async Task ReleaseProtectionAsync()
    {
        await Task.Run(() => HotspotPowerLease.Restore(powerOwner));
        await SharingGuard.ApplyAsync(lease!.Network, 0, lease.Subnets, release: true);
        File.Delete(JournalPath); lease = null; snapshot = null;
    }
}

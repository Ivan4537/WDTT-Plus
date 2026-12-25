using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.Service;

internal sealed partial class TransportRuntime : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object stateLock = new();
    private readonly Guid instanceId = Guid.NewGuid();
    private readonly Func<Underlay?> selectUnderlay;
    private readonly Func<Underlay?, string?> readSsid;
    private readonly Func<bool> remoteManagementActive;
    private readonly Func<uint, bool> otherVpnActive;
    private readonly TrustedNetworkLifecycle trusted = new();
    private readonly ConnectionJournal journal = new();
    private Process? process;
    private ProcessJob? job;
    private Task[] readers = [];
    private volatile StartRequest? desired;
    private volatile Underlay? underlay;
    private volatile string state = "disconnected";
    private long generation;
    private bool sleeping, disposed;
    private NetworkLifecycle networkLifecycle = new();
    private string? readyState;
    private VpnRebind rebind = new();
    private string pendingVkAccessIssue = "";
    private bool checkingHashes;
    private int? lastSlot;
    private bool lastVkAuthorized, lastVkTeams;
    private string teamsUser = "";
    private readonly Dictionary<int, TeamsIssue> teamsIssues = [];
    internal void SetTeamsUser(string sid) { lock (stateLock) { if (teamsUser.Length > 0 && teamsUser != sid) throw new UnauthorizedAccessException(); teamsUser = sid; } }
    private long startedAt, transportEpoch;
    private string trafficStatus = "";
    private string runtimeVersion = "", transportPath = "";
    private LogEntry? routingWarning;
    private readonly HashCheckProgress hashProgress = new();
    private readonly RuntimeTelemetryTracker telemetry = new();
    private readonly SessionTraffic traffic = new();
    private long drainingTrafficGeneration = -1;
    private readonly CaptchaQueue captchas = new();
    private volatile CancellationTokenSource? probeCancellation;
    private CancellationTokenSource? hashDeadline;
    private uint vpnInterfaceIndex;
    private ProxyNetworkBinding? proxyNetwork;
    private ProxyFirewall? proxyFirewall;

    internal TransportRuntime(Func<Underlay?>? selectUnderlay = null, Func<Underlay?, string?>? readSsid = null, Func<bool>? remoteManagementActive = null,
        Func<uint, bool>? otherVpnActive = null)
    {
        this.selectUnderlay = selectUnderlay ?? UnderlaySelector.Select;
        this.readSsid = readSsid ?? TrustedWifi.ReadSsid;
        this.remoteManagementActive = remoteManagementActive ?? RemoteManagement.HasActiveConnection;
        this.otherVpnActive = otherVpnActive ?? OtherVpnDetector.HasActiveFullTunnel;
    }

    private string reportedHotspotPower = "";
    public ServiceSnapshot Snapshot()
    {
        lock (stateLock)
        {
            var power = sharing.HotspotPowerState;
            if (power.Length > 0 && power != reportedHotspotPower)
            {
                reportedHotspotPower = power;
                Event(null, HotspotPowerPresentation.Message(power), HotspotPowerPresentation.NeedsAttention(power) ? "warning" : "info", "hotspot_power_" + power);
            }
        }
        lock (stateLock)
        {
        return new(state, desired?.Slot ?? lastSlot, generation, desired?.Mode ?? "", underlay?.Type ?? "", journal.Snapshot(routingWarning),
            state == "proxy_ready" ? desired?.ProxyPort ?? 0 : 0, desired?.Options.ProxyAuthentication ?? false,
            transportPath, startedAt, runtimeVersion, hashProgress.Snapshot(), instanceId, transportEpoch, vpnInterfaceIndex, captchas.Count(DateTimeOffset.UtcNow.ToUnixTimeSeconds()), desired == null ? "all" : RoutingPresentation.Code(desired.Routing), trusted.Ticket,
            telemetry.Snapshot(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds()),trafficStatus,
            traffic.Snapshot(state is "vpn_ready" or "proxy_ready", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            desired?.Options.ProxyAccess ?? "device", state == "proxy_ready" ? proxyNetwork?.Address ?? "" : "", mobileSharing.Snapshot ?? sharing.Snapshot,
            vkTurns.Count(DateTimeOffset.UtcNow.ToUnixTimeSeconds()), desired?.VkAuthorized ?? lastVkAuthorized, hashCheckAvailableAt, desired?.VkTeams ?? lastVkTeams, teamsIssues.Values.ToArray());
        }
    }
    public bool UsesMachineNetwork => desired != null || Volatile.Read(ref process) != null || sharing.Snapshot != null || mobileSharing.Snapshot != null;
    private void Event(string? nextState, string message, string level = "info", string code = "")
    {
        lock (stateLock)
        {
            bool changed = nextState != null && state != nextState;
            if (nextState != null) state = nextState;
            journal.Add(message, level, changed, desired?.Slot ?? lastSlot, code);
        }
    }
    public void CleanupProxyRules()
    {
        try { ProxyFirewall.RemoveStale(Path.Combine(AppContext.BaseDirectory, "tarvis-client.exe")); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        { Event(null, "Не удалось очистить прежние правила сетевого прокси.", "warning"); }
    }
    public async Task<ProxyAccessDetails> ProxyDetailsAsync(RuntimeExpectation expected, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (disposed || state != "proxy_ready" || desired == null || process is not { HasExited: false } ||
                expected.InstanceId != instanceId || expected.Generation != generation) throw new RuntimeChangedException();
            return new(instanceId, generation, desired.Options.ProxyAuthentication ? desired.Options.ProxyUsername : "",
                desired.Options.ProxyAuthentication ? desired.Options.ProxyPassword : "");
        }
        finally { gate.Release(); }
    }
    public async Task RetryProxyFirewallAsync(RuntimeExpectation expected, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (disposed || expected.InstanceId != instanceId || expected.Generation != generation || state != "proxy_ready" ||
                desired == null || process is not { HasExited: false } || !ProxyNetworking.IncludesLan(desired.Options.ProxyAccess))
                throw new RuntimeChangedException();
            var network = ProxyNetworks.Find(desired.Options.ProxyInterface);
            if (network == null || !ProxyNetworking.SameBinding(network, proxyNetwork)) throw new ProxyNetworkUnavailableException();
            // Create the replacement first. A failed retry retains the old rules
            // and never restarts or replaces a concurrently selected profile.
            var replacement = ProxyFirewall.Open(Path.Combine(AppContext.BaseDirectory, "tarvis-client.exe"), network,
                desired.ProxyPort, desired.Mode == "auto" || desired.Mode == "socks5" && desired.Options.ProxyUdp);
            var previous = proxyFirewall; proxyFirewall = replacement;
            try { previous?.Dispose(); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            { Event(null, "Не удалось удалить прежние правила сетевого прокси.", "warning"); }
            Event(null, "Доступ к сетевому прокси разрешён в брандмауэре Windows");
        }
        finally { gate.Release(); }
    }
    private async Task StartAsync(StartRequest start, bool checkHashes, CancellationToken token, RuntimeExpectation? expected = null, bool replaceCurrent = false, bool retryPending = false)
    {
        if (!checkHashes) PrepareMobileRequest(start);
        StartValidation.Validate(start, checkHashes);
        await gate.WaitAsync(token);
        bool changingConnection = false;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // Check under the same gate as stop/start. A manual command or service
            // restart invalidates the background request before any side effect.
            if (expected != null && !(replaceCurrent ? ProfileSwitch.CanReplace(expected, Snapshot(), desired != null)
                : BackgroundStartGuard.CanStart(expected, Snapshot(), desired != null)))
                throw new RuntimeChangedException();
            if (checkHashes && desired != null && state is not ("error" or "user_interaction_required"))
                throw new RuntimeBusyException();
            if (checkHashes && hashCheckAvailableAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw new HashCheckCooldownException();
            var selected = selectUnderlay();
            if (!checkHashes && VpnSharingPolicy.Mobile(start))
            {
                if (sharing.Snapshot != null || mobileSharing.Snapshot is { State: "paused" }) throw new VpnSharingException("sharing_state_unconfirmed");
            }
            else if (!checkHashes) sharing.Preflight(start, selected);
            if (!checkHashes && start.Mode != "vpn" && ProxyNetworking.IncludesLan(start.Options.ProxyAccess) && ProxyNetworks.Find(start.Options.ProxyInterface) == null)
                throw new ProxyNetworkUnavailableException();
            if (!checkHashes && start.Mode != "vpn" && ProxyNetworking.IncludesLan(start.Options.ProxyAccess)) ProxyFirewall.CheckAvailable();
            if (!checkHashes && start.Mode == "vpn" && VpnCoexistence.RequiresExclusiveRouting(start.Routing) && !IsTrusted(start, selected) && otherVpnActive(vpnInterfaceIndex))
            {
                if (desired == null) { lock (stateLock) lastSlot = start.Slot; Event("vpn_conflict", VpnCoexistence.Message, "warning"); }
                throw new OtherVpnActiveException();
            }
            if (!checkHashes && start.Mode == "vpn" && !IsTrusted(start, selected) && !start.ConfirmRemoteDisconnect && remoteManagementActive())
                throw new RemoteManagementException();
            changingConnection = true;
            if (checkHashes) lock (stateLock) hashCheckAvailableAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30;
            CancelProbe();
            // Проверка хешей не разрывает действующее подключение даже при гонке UI/CLI.
            await StopChildAsync();
            lock (stateLock) { desired = start; trusted.Reset(); }
            if (!checkHashes && VpnSharingPolicy.Mobile(start)) mobileSharing.Preparing(start.Options.MobileUseHostVpn);
            checkingHashes = checkHashes;
            networkLifecycle = new();
            lock (stateLock)
            {
                lastSlot = start.Slot; lastVkAuthorized = start.VkAuthorized; lastVkTeams = start.VkTeams; teamsIssues.Clear(); startedAt = 0; runtimeVersion = transportPath = ""; pathSamples.Reset();
                if (!checkHashes) traffic.Reset(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                hashProgress.Reset(checkHashes ? VkHashes.Normalize(start.Connection.Hashes)!.Split(',', StringSplitOptions.RemoveEmptyEntries).Length : 0);
            }
            Event(null, VkAccountDiagnostics.StartSummary(start.VkAuthorized, start.Options.VkCallsPreflight, checkHashes, start.VkTeams));
            underlay = selectUnderlay();
            networkLifecycle.Update(sleeping, underlay != null);
            if (await HoldForTrustedAsync(underlay)) return;
            if (sleeping || underlay == null) { Event(sleeping ? "suspended" : "waiting_network", sleeping ? "Подключение ожидает пробуждения" : UnderlaySelector.WaitingMessage(), code: sleeping ? "" : "network_access"); return; }
            // Сеть могла перестать быть доверенной, пока завершался прежний процесс.
            if (!checkHashes && start.Mode == "vpn" && !start.ConfirmRemoteDisconnect && remoteManagementActive())
            { CancelDesired(); Event("disconnected", "Запуск VPN остановлен: требуется подтверждение удалённого доступа"); throw new RemoteManagementException(); }
            await LaunchAsync(start, underlay, token, retryPending: retryPending);
        }
        catch (ProxyNetworkUnavailableException) when (changingConnection && desired != null)
        { await StopChildAsync(); Event("waiting_network", "Выбранная сеть прокси недоступна. Ожидаем её восстановления."); }
        catch (ProxyFirewallException error) when (changingConnection)
        {
            CancelDesired(); await StopChildAsync();
            Event("error", StatusText.Error(error.Code), "error", error.Code);
            throw;
        }
        catch (Exception error) when (error is RuntimeBusyException or RemoteManagementException or RuntimeChangedException or OtherVpnActiveException) { throw; }
        catch
        {
            // A failed validation/preflight must leave the existing operation
            // untouched. Only clean up after replacement actually began.
            if (changingConnection) { CancelDesired(); Event("error", teamsIssues.Count > 0 ? TeamsDiagnostics.Message(teamsIssues.Values.Last()) : "Не удалось запустить транспорт", "error"); await StopChildAsync(); }
            throw;
        }
        finally { gate.Release(); }
    }
    public Task DisconnectAsync(CancellationToken token) => DisconnectIfAsync(() => true, token);
    public async Task DisconnectIfAsync(Func<bool> mayStop, CancellationToken token)
    {
        if (!mayStop()) return;
        mobileSharing.CancelPending();
        CancelProbe();
        await gate.WaitAsync(token);
        try
        {
            // A new session may have logged in while an older logoff waited
            // for this runtime's operation. Preserve that session's connection.
            if (!mayStop()) return;
            CancelDesired(); lock (stateLock) { hashProgress.Interrupt("cancelled"); transportPath = ""; pathSamples.Reset(); }
            await StopChildAsync();
            await VpnSharingLease.PrepareHotspotPowerAsync(hotspotPreparationOwner, false);
            Event("disconnected", "Подключение остановлено");
        }
        finally { gate.Release(); }
    }
    public async Task NetworkChangedAsync(bool suspended, CancellationToken token)
    {
        if (suspended != sleeping) CancelProbe();
        await gate.WaitAsync(token);
        string stage = "underlay";
        try
        {
            if (disposed) return;
            sleeping = suspended;
            string previousSharingCode = sharing.Snapshot?.Code ?? "";
            try { await sharing.ObserveAsync(); }
            catch (Exception error) when (SharingFailure(error))
            { sharing.Failed(error is VpnSharingException typed ? typed.Code : "sharing_check_failed"); }
            if (sharing.Snapshot is { Code.Length: > 0 } observedSharing && observedSharing.Code != previousSharingCode)
                Event(null, VpnSharingPolicy.Message(observedSharing.Code), "warning", observedSharing.Code);
            if (!mobileSharing.Healthy()) { CancelDesired(); await StopChildAsync(); Event("error", VpnSharingPolicy.Message("sharing_mobile_route"), "warning", "sharing_mobile_route"); return; }
            if (desired == null || state == "user_interaction_required" || state == "error") return;
            Underlay? current = sleeping ? underlay : selectUnderlay();
            // Removing a crashed child's Wintun adapter also raises this event.
            // With the same physical network, let ObserveExit own completion;
            // do not race it by launching an unsolicited replacement process.
            if (process is { HasExited: true }) return;
            if (!sleeping && !checkingHashes && desired is { Mode: not "vpn" } proxyStart && ProxyNetworking.IncludesLan(proxyStart.Options.ProxyAccess))
            {
                var changed = ProxyNetworks.Find(proxyStart.Options.ProxyInterface);
                if (changed == null)
                {
                    CancelProbe(); if (process != null) await StopChildAsync();
                    if (state != "waiting_network") Event("waiting_network", "Выбранная сеть прокси недоступна. Ожидаем её восстановления.");
                    return;
                }
                if (!ProxyNetworking.SameBinding(changed, proxyNetwork))
                {
                    CancelProbe(); await StopChildAsync();
                }
            }
            bool networkChanged = current != null && underlay != null && current != underlay;
            IReadOnlyList<string> commands;
            lock (stateLock) commands = networkLifecycle.Update(sleeping, sleeping ? networkLifecycle.Online : current != null, networkChanged);
            // SSID может измениться без смены IP/маршрута: проверяем до раннего return.
            if (await HoldForTrustedAsync(current)) { underlay = current; return; }
            if (!sleeping && !checkingHashes && desired?.Mode == "vpn" && VpnCoexistence.RequiresExclusiveRouting(desired.Routing) && otherVpnActive(vpnInterfaceIndex))
            {
                CancelProbe(); CancelDesired(); await StopChildAsync();
                Event("vpn_conflict", VpnCoexistence.Message, "warning"); return;
            }
            if (commands.Count == 0 && (process != null || !networkLifecycle.Available))
            {
                if (!sleeping && state == "waiting_network" && current == null)
                {
                    string message = UnderlaySelector.WaitingMessage();
                    lock (stateLock)
                        if (journal.Snapshot().LastOrDefault(entry => entry.Code == "network_access" && entry.Slot == desired?.Slot)?.Message != message)
                            Event("waiting_network", message, code: "network_access");
                }
                return;
            }
            CancelProbe();
            lock (stateLock) { transportEpoch++; transportPath = ""; pathSamples.Reset(); }
            lock (stateLock) { captchas.Clear(); vkTurns.Clear(); }
            if (checkingHashes && startedAt != 0 && commands.Count != 0)
            {
                CancelDesired(); lock (stateLock) hashProgress.Interrupt("cancelled");
                await StopChildAsync();
                Event("error", "Сеть изменилась: повторите проверку хешей", "warning"); return;
            }
            if (networkChanged && current != null && desired is { } active && VpnSharingPolicy.Enabled(active))
            {
                if (VpnSharingPolicy.Mobile(active))
                {
                    if (mobileSharing.HasSubnetConflict)
                    {
                        CancelDesired(); await StopChildAsync();
                        Event("error", VpnSharingPolicy.Message("sharing_subnet_conflict"), "warning", "sharing_subnet_conflict");
                        return;
                    }
                }
                else
                {
                    await sharing.UpdateUnderlayAsync(current);
                    if (sharing.Snapshot is { Code: "sharing_subnet_conflict" })
                        Event(null, VpnSharingPolicy.Message("sharing_subnet_conflict"), "warning", "sharing_subnet_conflict");
                }
            }
            string? rebindCommand = null;
            lock (stateLock)
            {
                if (process != null && networkChanged && current != null && networkLifecycle.Available &&
                    desired is { Mode: "vpn" } &&
                    rebind.Supported && vpnInterfaceIndex != 0 && state is not ("error" or "user_interaction_required"))
                {
                    rebindCommand = rebind.Begin(current.IPv4Index, current.IPv6Index, current.Dns);
                    readyState = null;
                    Event("connecting", "Сеть изменилась. Переподключаем VPN.");
                }
            }
            if (process != null)
            {
                stage = "notify";
                using var notificationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                foreach (string command in commands)
                {
                    string frame = command == "CONNECTION_NETWORK" ? rebindCommand ?? command : command;
                    await process.StandardInput.WriteLineAsync(frame.AsMemory(), notificationDeadline.Token);
                }
                await process.StandardInput.FlushAsync(notificationDeadline.Token);
            }
            if (!networkLifecycle.Available)
            {
                if (desired != null && VpnSharingPolicy.Mobile(desired) && !rebind.Supported) await StopChildAsync();
                await sharing.PauseAsync("network-unavailable");
                Event(sleeping ? "suspended" : "waiting_network", sleeping ? "Транспорт приостановлен до пробуждения" : UnderlaySelector.WaitingMessage(), code: sleeping ? "" : "network_access");
                return;
            }
            if (current == null) throw new InvalidOperationException();
            // The child keeps Wintun, routes and WFP filters until an explicit stop.
            // Only a matching transport registration can restore readiness.
            if (rebindCommand != null) { underlay = current; return; }
            if (process != null && underlay != null && !underlay.SameBinding(current))
            {
                stage = "stop";
                await StopChildAsync(networkRestart: true);
            }
            underlay = current;
            if (process != null)
            {
                Event(readyState ?? "connecting", "Подключение к провайдеру восстановлено; транспорт возобновлён");
                if (readyState == "vpn_ready" && VpnRebind.ResumeSharing(desired, sharing.Snapshot, mobileSharing.Snapshot)) await ActivateSharingLockedAsync(generation, vpnInterfaceIndex);
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            stage = "start";
            if (trusted.Waiting && remoteManagementActive())
            { await HoldForTrustedAsync(current); return; }
            lock (stateLock) trusted.Reset();
            if (desired is not { } start) return;
            await LaunchAsync(start, current, timeout.Token);
        }
        catch (ProxyNetworkUnavailableException)
        { CancelProbe(); await StopChildAsync(); Event("waiting_network", "Выбранная сеть прокси недоступна. Ожидаем её восстановления."); }
        catch (ProxyFirewallException error)
        { CancelDesired(); await StopChildAsync(); Event("error", StatusText.Error(error.Code), "error", error.Code); }
        catch (Exception error)
        {
            CancelDesired(); lock (stateLock) hashProgress.Interrupt("cancelled");
            string code = error is System.ComponentModel.Win32Exception native ? $"win32:{native.NativeErrorCode}" :
                error is OperationCanceledException ? "cancelled" : "failed";
            Event("error", $"Смена сети: транспорт остановлен ({stage}, {code})", "error");
            await StopChildAsync();
        }
        finally { gate.Release(); }
    }

    private void CancelDesired()
    { lock (stateLock) { desired = null; trusted.Reset(); } }

    private bool IsTrusted(StartRequest start, Underlay? current) => !sleeping && current?.Type == "Wireless80211" &&
        start.Mode == "vpn" && start.TrustedNetworks.Enabled && TrustedNetworks.Matches(start.TrustedNetworks, readSsid(current));

    private async Task<bool> HoldForTrustedAsync(Underlay? current)
    {
        if (checkingHashes || desired is not { Mode: "vpn", TrustedNetworks.Enabled: true } start) return false;
        bool matches = IsTrusted(start, current);
        bool needsAuthorization = trusted.Waiting && !matches && !sleeping && current != null && (start.ManagedProfile || remoteManagementActive());
        TrustedNetworkAction action;
        lock (stateLock) action = trusted.Observe(sleeping, current != null, matches, needsAuthorization);
        switch (action)
        {
            case TrustedNetworkAction.None: return false;
            case TrustedNetworkAction.Resume:
                // Намерение очищается только перед фактическим запуском после
                // повторной проверки RDP/WinRM, а не при первом наблюдении сети.
                return false;
            case TrustedNetworkAction.Stop:
                CancelProbe(); await StopChildAsync();
                Event("trusted_network", "Доверенная Wi-Fi сеть: VPN остановлен до выхода из сети"); return true;
            default:
                string next = action switch { TrustedNetworkAction.WaitTrusted => "trusted_network", TrustedNetworkAction.WaitSleep => "suspended",
                    TrustedNetworkAction.WaitNetwork => "waiting_network", _ => "trusted_resume_required" };
                if (state != next) Event(next, action switch {
                    TrustedNetworkAction.WaitTrusted => "Доверенная Wi-Fi сеть: VPN ожидает выхода из сети",
                    TrustedNetworkAction.WaitSleep => "VPN ожидает пробуждения после доверенной сети",
                    TrustedNetworkAction.WaitNetwork => "VPN ожидает подключения к провайдеру после доверенной Wi-Fi",
                    _ => "Восстановление VPN ожидает свежей проверки профиля или подтверждения удалённого доступа" });
                return true;
        }
    }

    public async Task ResumeTrustedAsync(StartRequest start, TrustedResume resume, CancellationToken token)
    {
        PrepareMobileRequest(start);
        StartValidation.Validate(start);
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (resume.InstanceId != instanceId || state != "trusted_resume_required" || desired == null ||
                !trusted.Accept(resume.Ticket) || !TrustedNetworks.SameStart(desired, start)) throw new RuntimeBusyException();
            var current = selectUnderlay();
            if (sleeping || current == null || IsTrusted(start, current))
            {
                await HoldForTrustedAsync(current);
                throw new RuntimeBusyException();
            }
            // Старое подтверждение Connect не распространяется на новый сеанс RDP/WinRM.
            if (VpnCoexistence.RequiresExclusiveRouting(start.Routing) && otherVpnActive(vpnInterfaceIndex))
            {
                CancelDesired(); await StopChildAsync(); Event("vpn_conflict", VpnCoexistence.Message, "warning");
                throw new OtherVpnActiveException();
            }
            if (!start.ConfirmRemoteDisconnect && remoteManagementActive()) throw new RemoteManagementException();
            lock (stateLock) { trusted.Reset(); desired = start; }
            underlay = current; networkLifecycle = new();
            networkLifecycle.Update(false, true);
            await LaunchAsync(start, current, token);
        }
        catch (Exception error) when (error is RuntimeBusyException or RemoteManagementException or OtherVpnActiveException) { throw; }
        catch { CancelDesired(); await StopChildAsync(); Event("error", "Не удалось восстановить VPN после доверенной сети", "error"); throw; }
        finally { gate.Release(); }
    }
    private void CancelProbe()
    {
        try { probeCancellation?.Cancel(); } catch (ObjectDisposedException) { }
    }
    public async Task<ProxyCheck> CheckProxyAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (disposed || state is not ("proxy_ready" or "vpn_ready") || desired == null || process is not { HasExited: false }) throw new RuntimeBusyException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            probeCancellation = deadline;
            long checkedGeneration, checkedEpoch;
            lock (stateLock) { checkedGeneration = generation; checkedEpoch = transportEpoch; }
            var result = state == "vpn_ready" ? await VpnDiagnostics.CheckAsync(vpnInterfaceIndex, deadline.Token,
                RoutingPresentation.AddressesActive(desired.Routing) && !RoutingPresentation.ApplicationsActive(desired.Routing)) : await ProxyDiagnostics.CheckAsync(desired, deadline.Token,
                    ProxyNetworking.IncludesDevice(desired.Options.ProxyAccess) ? "127.0.0.1" : proxyNetwork!.Address);
            if (generation != checkedGeneration || state is not ("proxy_ready" or "vpn_ready") || process is not { HasExited: false }) throw new RuntimeBusyException();
            lock (stateLock) if (transportEpoch != checkedEpoch) throw new RuntimeBusyException();
            bool success = ConnectionDiagnostics.Successful(result);
            Event(null, success ? "Проверка подключения пройдена" : "Проверка подключения завершена: есть ограничения или ошибки", success ? "info" : "warning");
            return new(checkedGeneration, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), result, checkedEpoch);
        }
        finally { probeCancellation = null; gate.Release(); }
    }
    public CaptchaPrompt? Captcha()
    {
        lock (stateLock) return captchas.First(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }
    public async Task CompleteCaptchaAsync(CaptchaAnswer answer, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            lock (stateLock)
                if (disposed || process is not { HasExited: false } || desired == null || !networkLifecycle.Available || !captchas.Take(answer, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) throw new RuntimeBusyException();
            if (answer.Result.StartsWith("error:", StringComparison.OrdinalIgnoreCase) && !CaptchaInteraction.ContinuesAutomaticChain(answer.Result))
            {
                CancelDesired(); await StopChildAsync(); Event("disconnected", "Пользователь отменил CAPTCHA и подключение"); return;
            }
            await process!.StandardInput.WriteLineAsync($"CAPTCHA_RESULT|{answer.RequestId}|{answer.Result}".AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            Event(null, "Ответ CAPTCHA передан транспорту");
        }
        finally { gate.Release(); }
    }
    private async Task LaunchAsync(StartRequest start, Underlay network, CancellationToken token, bool retryPending = false)
    {
        TeamsStartup? teams = null;
        if (start.VkTeams)
        {
            try { teams = TeamsSessionStore.Open(teamsUser, start, retryPending); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                var issue = new TeamsIssue(0, "storage", "STORAGE", false);
                lock (stateLock) teamsIssues[0] = issue;
                Event(null, TeamsDiagnostics.Log(issue), "warning", "vk_teams_STORAGE");
                throw new IOException("Guest storage unavailable");
            }
        }
        string executable = Path.Combine(AppContext.BaseDirectory, "tarvis-client.exe");
        string manifest = Path.Combine(AppContext.BaseDirectory, "tarvis-client.exe.sha256");
        string expected = (await File.ReadAllTextAsync(manifest, token)).Trim();
        await using (var binary = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(binary, token));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Runtime integrity mismatch");
        }
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment.Remove("WDTT_CUSTOM_VK_CLIENT_ID"); info.Environment.Remove("WDTT_CUSTOM_VK_CLIENT_SECRET");
        foreach (string key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" }) info.Environment.Remove(key);
        var lan = !checkingHashes && start.Mode != "vpn" && ProxyNetworking.IncludesLan(start.Options.ProxyAccess)
            ? ProxyNetworks.Find(start.Options.ProxyInterface) ?? throw new ProxyNetworkUnavailableException() : null;
        foreach (string argument in TransportStart.Arguments(start, network.IPv4Index, network.IPv6Index, network.Dns, checkingHashes, lan)) info.ArgumentList.Add(argument);
        if (lan != null) proxyFirewall = ProxyFirewall.Open(executable, lan, start.ProxyPort, start.Mode == "auto" || start.Mode == "socks5" && start.Options.ProxyUdp);
        if (!checkingHashes && VpnSharingPolicy.Enabled(start) && !VpnSharingPolicy.Mobile(start)) await sharing.PrepareAsync(start, network);
        lock (stateLock) proxyNetwork = lan;
        job = new();
        var child = new Process { StartInfo = info };
        try { if (!child.Start()) throw new IOException("Runtime start failed"); }
        catch { child.Dispose(); throw; }
        process = child;
        job.Assign(process); // before delivering any secret or enabling transport
        long thisGeneration;
        lock (stateLock) { thisGeneration = ++generation; routingWarning = null; startedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); transportPath = ""; pathSamples.Reset(); }
        Event(checkingHashes ? "checking_hashes" : "connecting", checkingHashes ? "Запущена проверка VK-хешей" : "Транспорт запущен; ожидается подтверждение сервера");
        var hello = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        readers = [ReadAsync(process.StandardOutput, thisGeneration, hello), ReadAsync(process.StandardError, thisGeneration, null)];
        string version = await hello.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        if (!RuntimeContract.IsCompatible(version, start.Mode == "vpn" && !checkingHashes, !checkingHashes && start.Mode == "vpn" && (start.Routing.Mode != "all" || start.Routing.Dns.Length > 0), !checkingHashes && start.Mode == "vpn" && start.Routing.Applications.Mode != "all", !checkingHashes && start.Mode == "vpn" && RoutingPresentation.Combined(start.Routing), requireProxyLan: lan != null, requireSharing: !checkingHashes && VpnSharingPolicy.Enabled(start), requireMobileHotspot: !checkingHashes && VpnSharingPolicy.Mobile(start), requireMobileHostVpn: !checkingHashes && VpnSharingPolicy.Mobile(start) && start.Options.MobileUseHostVpn,
            requireMobileHostRules: !checkingHashes && VpnSharingPolicy.Mobile(start) && start.Options.MobileUseHostVpn &&
                (start.Routing.Mode != "all" || start.Routing.Applications.Mode != "all"))) throw new InvalidDataException("Runtime protocol mismatch");
        lock (stateLock) runtimeVersion = RuntimeContract.Version;
        await process.StandardInput.WriteLineAsync(TransportStart.StartupLine(start, checkingHashes, teams).AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        _ = ObserveExitAsync(process, thisGeneration, readers);
        if (checkingHashes) { hashDeadline = new(); _ = HashCheckDeadlineAsync(thisGeneration, hashDeadline.Token); }
    }
    private async Task HashCheckDeadlineAsync(long expectedGeneration, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(7), token); }
        catch (OperationCanceledException) { return; }
        await gate.WaitAsync();
        try
        {
            if (!disposed && checkingHashes && generation == expectedGeneration && desired != null)
            {
                CancelDesired(); lock (stateLock) hashProgress.Interrupt("cancelled");
                await StopChildAsync(); Event("error", "Время проверки хешей истекло", "warning");
            }
        }
        finally { gate.Release(); }
    }
    private async Task ObserveExitAsync(Process child, long startedGeneration, Task[] outputReaders)
    {
        try
        {
            await child.WaitForExitAsync();
            await Task.WhenAll(outputReaders); // последние результаты должны попасть в состояние до завершения проверки
            await gate.WaitAsync();
            try
            {
                if (process == child && generation == startedGeneration && desired != null && state != "user_interaction_required")
                {
                    bool completed = checkingHashes && child.ExitCode == 0 && hashProgress.Complete;
                    bool reportedFailure = state == "error";
                    if (!reportedFailure && !checkingHashes && desired.Mode != "vpn" && ProxyNetworking.IncludesLan(desired.Options.ProxyAccess) &&
                        ProxyNetworks.Find(desired.Options.ProxyInterface) == null)
                    {
                        await StopChildAsync();
                        Event("waiting_network", "Выбранная сеть прокси недоступна. Ожидаем её восстановления.");
                        return;
                    }
                    string accessIssue = !checkingHashes && readyState == null ? pendingVkAccessIssue : "";
                    string failure = accessIssue.Length > 0 ? VkConnectionIssue.Message(accessIssue) : teamsIssues.Count > 0 ? TeamsDiagnostics.Message(teamsIssues.Values.Last()) : TransportFailure.Describe("Процесс подключения завершился. Повторите подключение.", desired.Mode, OtherVpnObserved());
                    CancelDesired(); lock (stateLock) { hashProgress.Interrupt("cancelled"); transportPath = ""; pathSamples.Reset(); }
                    await StopChildAsync();
                    if (!reportedFailure) Event(completed ? "hash_check_complete" : accessIssue.Length > 0 ? "user_interaction_required" : "error",
                        completed ? "Проверка VK-хешей завершена" : failure, completed ? "info" : accessIssue.Length > 0 ? "warning" : "error",
                        accessIssue.Length > 0 ? "vk_account_" + accessIssue : "");
                }
            }
            finally { gate.Release(); }
        }
        catch (InvalidOperationException) { }
    }
    private async Task ReadAsync(StreamReader input, long startedGeneration, TaskCompletionSource<string>? hello)
    {
        // Bound each line before allocation; never write raw stdout to disk/EventLog.
        var line = new StringBuilder(1024);
        var buffer = new char[2048];
        bool overflow = false;
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
                for (int i = 0; i < read; i++)
                {
                    char c = buffer[i];
                    if (c == '\n')
                    {
                        if (!overflow)
                        {
                            string value = line.ToString().TrimEnd('\r');
                            if (value.StartsWith("WDTT_RUNTIME_", StringComparison.Ordinal)) hello?.TrySetResult(value);
                            else ParseLine(value, startedGeneration);
                        }
                        line.Clear(); overflow = false;
                    }
                    else if (line.Length < 4096) line.Append(c);
                    else overflow = true;
                }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
    private readonly RuntimePathTracker pathSamples = new();
    private void ParseLine(string line, long startedGeneration)
    {
        bool interaction = false;
        lock (stateLock)
        {
        // During graceful stop only the final numeric totals from the old child
        // may drain. Readiness/errors/captcha can never resurrect that operation.
        if (generation != startedGeneration && drainingTrafficGeneration == startedGeneration && TrafficCounters.Parse(line) is { } finalTraffic)
        { traffic.Apply(finalTraffic, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); return; }
        if (generation != startedGeneration || state is "user_interaction_required" or "error") return;
        if (line == "VPN_REBIND_V1") { rebind.Supported = true; return; }
        if (line.StartsWith("VPN_REBOUND_V1|", StringComparison.Ordinal))
        {
            if (rebind.Confirm(line))
            {
                readyState = "vpn_ready";
                Event(networkLifecycle.Available ? readyState : null, "VPN подключён через новую сеть.");
                if (networkLifecycle.Available && VpnRebind.ResumeSharing(desired, sharing.Snapshot, mobileSharing.Snapshot))
                    _ = ActivateSharingAsync(startedGeneration, vpnInterfaceIndex);
            }
            return;
        }
        if (line.StartsWith("VK_AUTH_REQUEST|", StringComparison.Ordinal))
        {
            if (desired is { VkAuthorized: true, VkTeams: false } && networkLifecycle.Available)
                vkTurns.Add(line, instanceId, generation, desired, checkingHashes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return; // Reserved IPC frames must never enter diagnostic parsers/logs.
        }
        if (desired is { VkTeams: false } && line.StartsWith("CAPTCHA_SOLVE|", StringComparison.Ordinal))
        {
            var prompt = CaptchaInteraction.Parse(line, instanceId, generation, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (prompt != null && !networkLifecycle.Available) return;
            if (prompt != null && networkLifecycle.Available && captchas.Add(prompt, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                Event(null, "Требуется CAPTCHA: нажмите «Открыть CAPTCHA»", "warning");
            else { Event("user_interaction_required", "Запрос CAPTCHA отклонён; повторите подключение", "warning"); CancelProbe(); _ = StopForInteractionAsync(startedGeneration); }
            return;
        }
        if (desired == null || RuntimeEvents.Parse(line, desired, checkingHashes, proxyNetwork) is not { } item) return;
        switch (item.Kind)
        {
            case "routing_begin": Event(null, item.Message, "info", "routing_start_" + generation); break;
            case "routing_plan":
                Event(null, item.Message, "info", item.Index > 0 ? $"routing_skipped_{generation}_{item.Index}" : "routing_plan");
                routingWarning = item.Index > 0 ? journal.Snapshot().LastOrDefault(entry => entry.Code == $"routing_skipped_{generation}_{item.Index}") : null;
                break;
            case "routing_detail": Event(null, item.Message, item.Level, item.Value); break;
            case "teams_ready":
                if (teamsIssues.Remove(item.Index)) Event(null, $"ВК Teams: гостевой доступ группы {item.Index + 1} восстановлен.", "info", "vk_teams_READY");
                break;
            case "teams_issue":
                var issue = TeamsDiagnostics.Parse(line)!; teamsIssues[issue.Group] = issue;
                Event(null, item.Message, "warning", "vk_teams_" + issue.Code); break;
            case "vk_issue":
                // A short-lived web token can expire while saved Calls/TURN
                // sessions still work. Let the native client report terminal
                // startup failure; this individual request must not stop peers.
                bool accessRefresh = desired.VkAuthorized && item.Value is "API_REFRESH_REQUIRED" or "SESSION_EXPIRED";
                if (accessRefresh) pendingVkAccessIssue = item.Value;
                Event(checkingHashes || accessRefresh ? null : "user_interaction_required",
                    accessRefresh ? "Для одного из запросов нужен свежий доступ ВК. Работающие каналы VPN сохраняются. Откройте «Аккаунт и хеши», чтобы обновить доступ." : item.Message,
                    item.Level, "vk_account_" + item.Value);
                interaction = !checkingHashes && !accessRefresh; break;
            case "traffic_counters": if (item.Traffic != null) traffic.Apply(item.Traffic, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); break;
            case "traffic_status": if (trafficStatus != item.Value) { bool initial=trafficStatus.Length==0; trafficStatus=item.Value; if (!initial || item.Value!="available") Event(null,item.Message,item.Level); } break;
            case "telemetry": if (item.Telemetry != null) telemetry.Apply(item.Telemetry, DateTimeOffset.UtcNow.ToUnixTimeSeconds()); break;
            case "hash": if (hashProgress.Apply(item)) Event(null, $"VK-хеш {item.Index}: {StatusText.Hash(item.Value)}"); break;
            case "proxy_ready": readyState = "proxy_ready"; Event(networkLifecycle.Available ? readyState : null, item.Message); break;
            case "mobile_tunnel" when state == "connecting" && vpnInterfaceIndex == 0:
                vpnInterfaceIndex = (uint)item.Index;
                Event(null, item.Message);
                _ = ActivateSharingAsync(startedGeneration, vpnInterfaceIndex);
                break;
            case "vpn_ready" when VpnSharingPolicy.Mobile(desired) && desired.Options.MobileUseHostVpn:
                if (vpnInterfaceIndex == (uint)item.Index) hostActivation?.TrySetResult(true);
                break;
            case "vpn_ready": readyState = "vpn_ready"; vpnInterfaceIndex = (uint)item.Index; Event(networkLifecycle.Available ? readyState : null, item.Message); if (VpnSharingPolicy.Enabled(desired)) _ = ActivateSharingAsync(startedGeneration, vpnInterfaceIndex); break;
            case "interaction": hashProgress.Interrupt("captcha"); Event("user_interaction_required", item.Message, item.Level); interaction = true; break;
            case "error": hostActivation?.TrySetResult(false); mobileSharing.CancelPending(); Event("error", item.Value == "network" ? TransportFailure.Describe(item.Message, desired.Mode, OtherVpnObserved()) : item.Message, item.Level,
                ServerAccessFailure.KnownCode(item.Value) || RoutingDiagnostics.KnownLogCode(item.Value) ? item.Value : ""); interaction = true; break;
            case "paths" or "path_ready" or "path_try" or "path_paused":
                if (networkLifecycle.Available)
                {
                    if (pathSamples.Apply(item, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) { transportEpoch++; CancelProbe(); }
                    transportPath = pathSamples.Current;
                    if (item.Message.Length > 0) Event(null, item.Message, item.Level);
                }
                break;
            default: Event(null, item.Message, item.Level); break;
        }
        }
        if (interaction) { CancelProbe(); _ = StopForInteractionAsync(startedGeneration); }
    }
    private async Task StopForInteractionAsync(long startedGeneration)
    {
        await gate.WaitAsync();
        try
        {
            if (!disposed && generation == startedGeneration && state is "user_interaction_required" or "error")
            { CancelDesired(); lock (stateLock) hashProgress.Interrupt("cancelled"); await StopChildAsync(); }
        }
        catch { Event("error", "Не удалось завершить транспорт", "error"); }
        finally { gate.Release(); }
    }
    private bool OtherVpnObserved()
    {
        // This is additional context after failure, never a proxy start veto.
        // An unavailable route table must not replace the original error.
        try { return otherVpnActive(vpnInterfaceIndex); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidDataException)
        { return false; }
    }
    private async Task StopChildAsync(bool preserveWindowsSharing = false, bool networkRestart = false)
    {
        // Pause before destroying the tunnel. Persistent filters also cover
        // abrupt child/service termination; this must never skip child cleanup.
        try { await mobileSharing.StopAsync(); if (!preserveWindowsSharing) await sharing.PauseAsync(); }
        catch (Exception error) when (SharingFailure(error))
        { sharing.Failed("sharing_guard_failed"); Event(null, "Раздача VPN остановлена с ошибкой настройки сети. Сохранённая защита остаётся включённой.", "warning", "sharing_guard_failed"); }
        hashDeadline?.Cancel(); hashDeadline?.Dispose(); hashDeadline = null;
        // Invalidate state events before awaiting the child, retaining only a
        // narrow numeric-counter drain until its stdout/stderr readers finish.
        lock (stateLock)
        {
            drainingTrafficGeneration = process == null ? -1 : generation;
            generation++; routingWarning = null; transportEpoch++; transportPath = ""; pathSamples.Reset();
            vpnInterfaceIndex = 0; readyState = null; rebind = new(); pendingVkAccessIssue = "";
            captchas.Clear(); vkTurns.Clear(); telemetry.Reset(); trafficStatus = "";
            // Withdraw readiness together with the old interface, before STOP releases its filters.
            if (networkRestart)
                Event("connecting", "Сеть изменилась. Устанавливаем подключение заново.");
        }
        var firewall = proxyFirewall; proxyFirewall = null;
        lock (stateLock) proxyNetwork = null;
        try { firewall?.Dispose(); }
        catch { Event(null, "Не удалось убрать временное правило сетевого прокси. Слушатели прокси останавливаются.", "warning"); }
        Process? old = process;
        process = null;
        if (old != null)
        {
            try
            {
                if (!old.HasExited)
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try
                    {
                        try { await old.StandardInput.WriteLineAsync("STOP".AsMemory(), deadline.Token); await old.StandardInput.FlushAsync(deadline.Token); old.StandardInput.Close(); }
                        catch (IOException) { }
                        await old.WaitForExitAsync(deadline.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        job?.Dispose();
                        if (!old.HasExited) old.Kill(entireProcessTree: true); // also handles failed Job assignment
                        await old.WaitForExitAsync();
                    }
                }
                await Task.WhenAll(readers);
            }
            finally { old.Dispose(); job?.Dispose(); job = null; readers = []; lock (stateLock) { drainingTrafficGeneration = -1; traffic.EndProcess(); } }
        }
        readers = []; job?.Dispose(); job = null;
        lock (stateLock) { drainingTrafficGeneration = -1; traffic.EndProcess(); }
    }
    public async ValueTask DisposeAsync()
    {
        CancelProbe();
        await gate.WaitAsync();
        try { disposed = true; CancelDesired(); await StopChildAsync(); await VpnSharingLease.PrepareHotspotPowerAsync(hotspotPreparationOwner, false); }
        finally { gate.Release(); }
        // In-flight OS notifications/exit observers may still enter the gate.
        // It has no WaitHandle, so leaving it undisposed retains no OS resource.
    }
}

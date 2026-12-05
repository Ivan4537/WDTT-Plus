using System.Net.NetworkInformation;
using System.Diagnostics;
using Windows.Devices.Radios;
using Windows.Networking;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Tarvis.Core;

namespace Tarvis.Platform;

// Credentials stay in the interactive user's UI. Do not serialize this object,
// send it through the service pipe, or include it in diagnostics.
public sealed class MobileHotspotInfo(string state, string name, string password)
{
    public string State { get; } = state;
    public string Name { get; } = name;
    public string Password { get; } = password;
}

public sealed record MobileHotspotClient(string Name, string Address, string MacAddress)
{
    public override string ToString() => "MobileHotspotClient [protected]";
}

public sealed record MobileHotspotClients(uint Count, uint Maximum, IReadOnlyList<MobileHotspotClient>? Devices);

public sealed class MobileHotspotException(string message, string code = "") : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class MobileHotspot
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HotspotOwnership ownership = new();
    private NetworkOperatorTetheringManager? ownedManager;
    private Guid ownedSource;
    private NetworkOperatorTetheringManager? currentManager;
    private Guid currentSource;
    private Guid currentTarget;
    private readonly SemaphoreSlim vpnClientGate = new(1, 1);
    private NetworkOperatorTetheringManager? vpnClientsManager;
    private Guid vpnClientsLease;
    public bool OwnsHotspot => ownership.Owned;
    public bool StopRequested => ownership.StopRequested;
    public bool RequestStop(int slot) => ownership.RequestStop(slot);
    public void KeepRunning(int slot) => ownership.KeepRunning(slot);
    public static bool IsWirelessInterface(string interfaceId) => NetworkInterface.GetAllNetworkInterfaces().Any(value =>
        Guid.TryParse(value.Id, out var id) && Guid.TryParse(interfaceId, out var selected) && id == selected &&
        value.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
    private static Guid SourceId()
    {
        var underlay = UnderlaySelector.Select();
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(value =>
            value.Supports(NetworkInterfaceComponent.IPv4) && value.GetIPProperties().GetIPv4Properties()?.Index == underlay?.IPv4Index);
        if (adapter == null || !Guid.TryParse(adapter.Id, out var id))
            throw new MobileHotspotException("Для хот-спота нужно доступное подключение компьютера к интернету.");
        return id;
    }
    private static NetworkOperatorTetheringManager Manager(Guid id, NetworkAdapter? target = null)
    {
        var internet = NetworkInformation.GetInternetConnectionProfile();
        var profile = internet?.NetworkAdapter?.NetworkAdapterId == id ? internet :
            NetworkInformation.GetConnectionProfiles().Where(value => value.NetworkAdapter?.NetworkAdapterId == id)
                .OrderByDescending(value => value.GetNetworkConnectivityLevel()).FirstOrDefault();
        if (profile == null)
        {
            var adapter = NetworkInformation.GetHostNames().Select(host => host.IPInformation?.NetworkAdapter)
                .FirstOrDefault(candidate => candidate?.NetworkAdapterId == id);
            if (adapter != null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var connected = adapter.GetConnectedProfileAsync().AsTask(deadline.Token).GetAwaiter().GetResult();
                if (connected?.NetworkAdapter?.NetworkAdapterId == id) profile = connected;
            }
        }
        if (profile == null) throw new MobileHotspotException("Windows не предоставила подключение для хот-спота. Откройте его параметры.");
        var capability = NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile);
        if (capability != TetheringCapability.Enabled)
            throw new MobileHotspotException(capability.ToString() switch
            {
                "DisabledByHardwareLimitation" => "Wi-Fi адаптер не поддерживает мобильный хот-спот или сейчас недоступен.",
                "DisabledByGroupPolicy" => "Мобильный хот-спот запрещён настройками администратора Windows.",
                _ => "Windows не разрешила управлять хот-спотом из приложения. Включите его в параметрах Windows."
            }, HotspotFailure.CapabilityCode(capability.ToString()));
        // No registry changes, service restarts, new password or replacement
        // access-point configuration: use the user's existing Windows settings.
        return target == null ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile) :
            NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile, target);
    }
    private static MobileHotspotInfo Read(NetworkOperatorTetheringManager manager)
    {
        var configuration = manager.GetCurrentAccessPointConfiguration();
        return new(manager.TetheringOperationalState.ToString(), configuration.Ssid, configuration.Passphrase);
    }
    private static async Task TraceRadiosAsync(Guid source)
    {
#if TARVIS_ICS_COM_DIAGNOSTICS
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var radios = await Radio.GetRadiosAsync().AsTask(deadline.Token);
            foreach (var radio in radios.Where(value => value.Kind == RadioKind.WiFi).Take(8))
                MobileHotspotTrace.Record("wifi-radio", source, Guid.Empty, "Observed", radio.State.ToString());
        }
        catch (Exception error) when (SystemFailure(error) || error is OperationCanceledException)
        { MobileHotspotTrace.Record("wifi-radio", source, Guid.Empty, "Unavailable", "Unknown", hresult: error.HResult); }
#else
        await Task.CompletedTask;
#endif
    }
    internal static NetworkOperatorTetheringManager VpnManager() => Manager(new Guid(VpnSharingPolicy.TunnelInterface));
    private NetworkOperatorTetheringManager CurrentManager()
    {
        var source = SourceId();
        if (currentManager == null || currentSource != source)
        { currentManager = Manager(source); currentSource = source; currentTarget = Guid.Empty; }
        return currentManager;
    }
    public async Task<MobileHotspotInfo> ReadAsync()
    {
        await gate.WaitAsync();
        try { return await Task.Run(() => Read(CurrentManager())); }
        catch (Exception error) when (SystemFailure(error)) { throw Failure(error); }
        finally { gate.Release(); }
    }
    // Read the clients of the same VPN connection profile that owns the hotspot.
    // Keep names and addresses in the interactive app, outside service snapshots.
    public async Task<MobileHotspotClients?> ReadVpnClientsAsync(Guid lease, bool includeDevices)
    {
        await vpnClientGate.WaitAsync();
        try
        {
            return await Task.Run<MobileHotspotClients?>(() =>
            {
                if (vpnClientsManager == null || vpnClientsLease != lease)
                {
                    vpnClientsManager = VpnManager();
                    vpnClientsLease = lease;
                }
                if (vpnClientsManager.TetheringOperationalState != TetheringOperationalState.On) return null;
                uint count = vpnClientsManager.ClientCount;
                uint maximum = vpnClientsManager.MaxClientCount;
                MobileHotspotClient[]? devices = null;
                try
                {
                    if (includeDevices)
                        devices = vpnClientsManager.GetTetheringClients().Select(ReadClient)
                            .OrderBy(device => device.MacAddress, StringComparer.Ordinal).ToArray();
                }
                catch (Exception error) when (SystemFailure(error)) { }
                return new MobileHotspotClients(Math.Max(count, (uint)(devices?.Length ?? 0)), maximum, devices);
            });
        }
        catch (Exception error) when (SystemFailure(error) || error is MobileHotspotException or OperationCanceledException)
        {
            vpnClientsManager = null;
            return null;
        }
        finally { vpnClientGate.Release(); }
    }

    private static MobileHotspotClient ReadClient(NetworkOperatorTetheringClient client)
    {
        var hosts = client.HostNames;
        string name = hosts.FirstOrDefault(host => host.Type == HostNameType.DomainName)?.DisplayName ?? "";
        name = string.Concat(name.Where(character => !char.IsControl(character) &&
            char.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.Format)).Trim().TrimEnd('.');
        var address = hosts.FirstOrDefault(host => host.Type == HostNameType.Ipv4) ??
            hosts.FirstOrDefault(host => host.Type == HostNameType.Ipv6);
        return new(name, address?.CanonicalName ?? "", client.MacAddress ?? "");
    }

    internal static string Identity(NetworkOperatorTetheringManager manager, Guid source)
    {
        var config = manager.GetCurrentAccessPointConfiguration();
        var value = System.Text.Json.JsonSerializer.Serialize(new[] { source.ToString("D"), config.Ssid, config.Passphrase });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    }
    // Tethering objects are apartment-bound. ReadAsync creates them in the MTA;
    // use that same apartment for start/stop and all async continuations too.
    // Returning only our data object keeps WinRT objects away from the UI STA.
    public async Task<MobileHotspotInfo> StartAsync(int? owningVpnSlot = null)
    {
        // RequestAccessAsync must originate from the interactive UI thread.
        // Only a single unambiguous, switched-off Wi-Fi radio is eligible;
        // never enable Bluetooth or choose between multiple physical adapters.
        bool wifiAccess = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var radios = (await Radio.GetRadiosAsync().AsTask(deadline.Token)).Where(value => value.Kind == RadioKind.WiFi).ToArray();
            if (radios.Length == 1 && radios[0].State == RadioState.Off)
                wifiAccess = await Radio.RequestAccessAsync().AsTask(deadline.Token) == RadioAccessStatus.Allowed;
        }
        catch (Exception error) when (SystemFailure(error) || error is OperationCanceledException) { }
        return await Task.Run(() => StartInMtaAsync(owningVpnSlot, wifiAccess));
    }
    internal static async Task PrepareWifiAsync(Guid source)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var radios = (await Radio.GetRadiosAsync().AsTask(deadline.Token)).Where(value => value.Kind == RadioKind.WiFi).ToArray();
            if (radios.Length != 1 || radios[0].State != RadioState.Off) return;
            var radio = radios[0];
            var status = await radio.SetStateAsync(RadioState.On).AsTask(deadline.Token);
            var watch = Stopwatch.StartNew();
            while (status == RadioAccessStatus.Allowed && radio.State == RadioState.Off && watch.Elapsed < TimeSpan.FromSeconds(8))
                await Task.Delay(200);
            MobileHotspotTrace.Record("wifi-enable", source, Guid.Empty, status.ToString(), radio.State.ToString(), watch.ElapsedMilliseconds);
        }
        catch (Exception error) when (SystemFailure(error) || error is OperationCanceledException)
        { MobileHotspotTrace.Record("wifi-enable", source, Guid.Empty, "Unavailable", "Unknown", hresult: error.HResult); }
    }
    private async Task<MobileHotspotInfo> StartInMtaAsync(int? owningVpnSlot, bool wifiAccess)
    {
        await gate.WaitAsync();
        var watch = Stopwatch.StartNew();
        string phase = "manager";
        try
        {
            var manager = CurrentManager();
            var source = currentSource;
            phase = "initial-state";
            string initial = manager.TetheringOperationalState.ToString();
            MobileHotspotTrace.Record("start-request", source, currentTarget, "Begin", initial);
            if (initial == "On") return Read(manager);
            if (initial == "Off" && wifiAccess) await PrepareWifiAsync(source);
            await TraceRadiosAsync(source);
            // Use Windows' Wi-Fi selection, for both built-in and USB radios.
            // Supplying the physical Wi-Fi adapter as the private interface can
            // differ from Windows' selected Wi-Fi Direct sharing interface.
            // Never replace the user's selected downstream NIC or AP settings.
            phase = "start";
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var result = await HotspotStart.RunAsync(() => manager.TetheringOperationalState.ToString(), async () =>
            {
                var reply = await manager.StartTetheringAsync().AsTask(deadline.Token);
                // Provider text can contain external data. Retain only numeric
                // Windows error codes, never SSID/password or the raw message.
                var codes = System.Text.RegularExpressions.Regex.Matches(reply.AdditionalErrorMessage ?? "", @"\b0x[0-9a-fA-F]{8}\b")
                    .Select(value => value.Value.ToUpperInvariant()).Distinct().Take(8).ToArray();
                MobileHotspotTrace.Record("start-result", source, currentTarget, reply.Status.ToString(), manager.TetheringOperationalState.ToString(), watch.ElapsedMilliseconds,
                    errorCodes: codes, hasDetails: !string.IsNullOrEmpty(reply.AdditionalErrorMessage));
                return reply.Status.ToString();
            }, observe: state => MobileHotspotTrace.Record("start-observe", source, currentTarget, "Observed", state, watch.ElapsedMilliseconds));
            MobileHotspotTrace.Record("start-settled", source, currentTarget, result.Status, result.State, watch.ElapsedMilliseconds);
            phase = "ready";
            if (result.State != "On")
            {
                await TraceRadiosAsync(source);
                throw new MobileHotspotException(HotspotStart.FailureMessage(result.Status, result.State), HotspotFailure.OperationCode(result.Status));
            }
            if (owningVpnSlot is int slot && result.StartedByUs)
            {
                ownership.Started(slot, Identity(manager, source)); ownedManager = manager; ownedSource = source;
            }
            return Read(manager);
        }
        catch (MobileHotspotException error)
        {
            MobileHotspotTrace.Record("start-not-ready", currentSource, currentTarget, "NotReady", "Unknown", watch.ElapsedMilliseconds, phase: phase);
            string code = await MobileHotspotFailure.CodeAsync(error);
            if (code != "sharing_mobile_failed") throw new MobileHotspotException(VpnSharingPolicy.Message(code), code);
            throw;
        }
        catch (OperationCanceledException error)
        {
            MobileHotspotTrace.Record("start-error", currentSource, currentTarget, "Timeout", "Unknown", watch.ElapsedMilliseconds, error.HResult, phase: phase);
            throw new MobileHotspotException("Windows не завершила включение хот-спота вовремя. Проверьте его состояние в параметрах Windows перед повторной попыткой.");
        }
        catch (Exception error) when (SystemFailure(error))
        {
            MobileHotspotTrace.Record("start-error", currentSource, currentTarget, "SystemError", "Unknown", watch.ElapsedMilliseconds, error.HResult, phase: phase);
            string code = await MobileHotspotFailure.CodeAsync(error);
            if (code != "sharing_mobile_failed") throw new MobileHotspotException(VpnSharingPolicy.Message(code), code);
            throw Failure(error);
        }
        finally { gate.Release(); }
    }
    private void ObserveOwned()
    {
        if (!ownership.Owned || ownedManager == null) return;
        try
        {
            if (SourceId() != ownedSource) { ownership.Clear(); return; }
            ownership.Observe(ownedManager.TetheringOperationalState.ToString(), Identity(ownedManager, ownedSource));
        }
        catch { ownership.Clear(); } // No proof of ownership: leave Windows alone.
    }
    public async Task ObserveOwnedAsync()
    {
        if (!ownership.Owned || !await gate.WaitAsync(0)) return;
        try { await Task.Run(ObserveOwned); }
        finally { gate.Release(); }
    }
    public Task<bool> StopOwnedAsync() => Task.Run(StopOwnedInMtaAsync);
    private async Task<bool> StopOwnedInMtaAsync()
    {
        await gate.WaitAsync();
        var watch = Stopwatch.StartNew();
        try
        {
            ObserveOwned();
            if (!ownership.Owned || !ownership.StopRequested || ownedManager == null)
            {
                MobileHotspotTrace.Record("stop-skipped", currentSource, currentTarget, "NotOwnedOrNotRequested", "Unknown");
                return false;
            }
            MobileHotspotTrace.Record("stop-request", ownedSource, currentTarget, "Begin", ownedManager.TetheringOperationalState.ToString());
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var manager = ownedManager;
            var result = await HotspotStop.RunAsync(() => manager.TetheringOperationalState.ToString(), async () =>
            {
                var reply = await manager.StopTetheringAsync().AsTask(deadline.Token);
                MobileHotspotTrace.Record("stop-result", ownedSource, currentTarget, reply.Status.ToString(), manager.TetheringOperationalState.ToString(), watch.ElapsedMilliseconds);
                return reply.Status.ToString();
            }, observe: state => MobileHotspotTrace.Record("stop-observe", ownedSource, currentTarget, "Observed", state, watch.ElapsedMilliseconds));
            MobileHotspotTrace.Record("stop-settled", ownedSource, currentTarget, result.Status, result.State, watch.ElapsedMilliseconds);
            ownership.Clear(); ownedManager = null;
            if (result.State != "Off")
                throw new MobileHotspotException("Windows не выключила хот-спот. Проверьте его состояние в параметрах Windows.");
            return true;
        }
        catch (OperationCanceledException) { ownership.Clear(); throw new MobileHotspotException("Windows не подтвердила выключение хот-спота. Проверьте его состояние в параметрах Windows."); }
        catch (Exception error) when (SystemFailure(error)) { ownership.Clear(); throw Failure(error); }
        finally { gate.Release(); }
    }
    private static bool SystemFailure(Exception error) => error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or
        NetworkInformationException or InvalidOperationException or NotSupportedException or TypeLoadException or DllNotFoundException;
    private static MobileHotspotException Failure(Exception error) => new(error.HResult == unchecked((int)0x80070426)
        ? "Служба хот-спота Windows не запущена. Откройте параметры хот-спота и попробуйте включить его там."
        : "Windows не предоставила доступ к хот-споту. Управление и пароль доступны в параметрах Windows.");
}

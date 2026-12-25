using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.Service;

internal sealed partial class TransportRuntime
{
    private readonly MobileVpnSharing mobileSharing = new();
    private TaskCompletionSource<bool>? hostActivation;

    private async Task ActivateMobileHostAsync(CancellationToken token)
    {
        if (desired is { } profile && VpnCoexistence.RequiresExclusiveRouting(profile.Routing) && otherVpnActive(vpnInterfaceIndex))
            throw new VpnSharingException("sharing_host_conflict");
        var child = process ?? throw new VpnSharingException("sharing_tunnel_missing");
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        lock (stateLock) hostActivation = confirmation;
        try
        {
            await child.StandardInput.WriteLineAsync("MOBILE_HOST_ACTIVATE".AsMemory(), deadline.Token);
            await child.StandardInput.FlushAsync(deadline.Token);
            var exited = child.WaitForExitAsync(deadline.Token);
            var first = await Task.WhenAny(confirmation.Task, exited).WaitAsync(deadline.Token);
            if (first != confirmation.Task || !await confirmation.Task) throw new VpnSharingException("sharing_host_dns");
        }
        finally { deadline.Cancel(); lock (stateLock) hostActivation = null; }
    }
    private static void PrepareMobileRequest(StartRequest start)
    {
        if (!VpnSharingPolicy.Enabled(start)) return;
        if (MobileVpnSharing.IsWifiDirect(start.Options.VpnSharingInterface))
            start.Options.VpnSharingInterface = VpnSharingPolicy.MobileHotspot + ":" + start.Options.VpnSharingInterface;
        if (VpnSharingPolicy.Mobile(start) && !start.Options.MobileUseHostVpn) start.Routing = VpnSharingPolicy.MobileRouting(start.Routing.Dns);
    }
    private readonly VpnSharingLease sharing = new();
    private readonly Guid hotspotPreparationOwner = Guid.NewGuid();
    public async Task HotspotPowerAsync(RuntimeExpectation expected, bool prepare, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (disposed || expected.InstanceId != instanceId || expected.Generation != generation) throw new RuntimeChangedException();
            await VpnSharingLease.PrepareHotspotPowerAsync(hotspotPreparationOwner, prepare);
        }
        finally { gate.Release(); }
    }
    public async Task<IReadOnlyList<NetworkCandidate>> NetworksAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            // Keep unavailable adapters visible in settings. This does not make
            // them eligible for a new connection: preflight reads live state.
            var result = ProxyNetworks.Read(includeUnavailable: true).Select(value => new NetworkCandidate(value.InterfaceId, value.Name, value.Address, value.AllowedCidr, value.Kind, value.HasGateway, value.State)).ToArray();
            if (result.Length > 128 || result.Any(value => value.Name.Length > 256)) throw new IOException("Network list too large");
            if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result, PipeProtocol.Json).Length > 48 * 1024) throw new IOException("Network list too large");
            return result;
        }
        finally { gate.Release(); }
    }
    private static bool SharingFailure(Exception error) => error is VpnSharingException or IOException or UnauthorizedAccessException or InvalidOperationException or
        System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or System.ComponentModel.Win32Exception or OperationCanceledException;
    public void RecoverSharing()
    {
        try { sharing.RecoverAsync().GetAwaiter().GetResult(); mobileSharing.RecoverAsync().GetAwaiter().GetResult(); }
        catch (Exception error) when (SharingFailure(error) || error is System.Text.Json.JsonException)
        { sharing.Failed("sharing_guard_failed"); Event(null, "Не удалось восстановить состояние раздачи VPN. Сохранённая защита не снята. Откройте раздел «Подключение» и проверьте сеть.", "warning", "sharing_guard_failed"); }
    }
    private async Task ActivateSharingAsync(long expectedGeneration, uint index)
    {
        await gate.WaitAsync();
        try { await ActivateSharingLockedAsync(expectedGeneration, index); }
        finally { gate.Release(); }
    }
    public async Task RetrySharingAsync(Guid leaseId, RuntimeExpectation expected, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (expected.InstanceId != instanceId || expected.Generation != generation || leaseId == Guid.Empty ||
                sharing.Snapshot is not { } current || current.LeaseId != leaseId || current.State == "preparing" ||
                disposed || state != "vpn_ready" || process is not { HasExited: false } || vpnInterfaceIndex == 0 ||
                desired == null || !VpnSharingPolicy.Enabled(desired) ||
                !Guid.TryParse(desired.Options.VpnSharingInterface, out var network) ||
                !Guid.TryParse(current.InterfaceId, out var guardedNetwork) || network != guardedNetwork)
                throw new RuntimeChangedException();
            sharing.Preparing(leaseId);
            Event(null, "Повторная настройка раздачи в действующем VPN");
            // ICS runs under the same runtime gate as initial activation, but
            // does not keep the UI's pipe request waiting through Windows RPC.
            _ = ActivateSharingAsync(generation, vpnInterfaceIndex);
        }
        finally { gate.Release(); }
    }
    private async Task ActivateSharingLockedAsync(long expectedGeneration, uint index)
    {
        try
        {
            if (disposed || generation != expectedGeneration || process is not { HasExited: false } || desired == null || !VpnSharingPolicy.Enabled(desired)) return;
            bool staged = VpnSharingPolicy.Mobile(desired) && desired.Options.MobileUseHostVpn;
            if (!staged && !VpnRebind.ResumeSharing(desired, sharing.Snapshot, mobileSharing.Snapshot)) return;
            if (state != (staged ? "connecting" : "vpn_ready") || index != vpnInterfaceIndex) return;
            if (VpnSharingPolicy.Mobile(desired))
            {
                try
                {
                    await mobileSharing.StartAsync(index, VpnSharingPolicy.MobileTarget(desired.Options.VpnSharingInterface),
                        desired.Options.MobileUseHostVpn, desired.Routing.Mode == "all", ActivateMobileHostAsync);
                }
                catch (Exception error)
                {
                    string code = await MobileHotspotFailure.CodeAsync(error);
                    string detail = error switch
                    {
                        VpnSharingException => "",
                        MobileHotspotException => " " + error.Message,
                        System.Runtime.InteropServices.COMException => $" HRESULT 0x{error.HResult:X8}.",
                        System.ComponentModel.Win32Exception windows => $" Код Windows: 0x{windows.NativeErrorCode:X8}.",
                        OperationCanceledException => " Время ожидания истекло или запуск отменён.",
                        _ => $" Этап: {mobileSharing.Snapshot?.Code ?? "starting_hotspot"}. Код Windows: 0x{error.HResult:X8}."
                    };
                    CancelDesired(); await StopChildAsync();
                    if (state != "error") Event("error", VpnSharingPolicy.Message(code) + detail, "warning", code);
                    return;
                }
            }
            else await sharing.ActivateAsync(index);
            if (staged) { lock (stateLock) { readyState = "vpn_ready"; Event(readyState, "Устройства хот-спота используют VPN. Компьютер использует правила профиля."); } }
            else Event(null, "Раздача VPN готова. Устройства в выбранной сети используют подключение TARVIS.");
        }
        catch (Exception error) when (SharingFailure(error))
        {
            string code = error switch
            {
                VpnSharingException typed => typed.Code,
                InternetSharingException { TimedOut: true } => "sharing_windows_timeout",
                InternetSharingException { WindowsError: unchecked((int)0x80070005) } => "sharing_windows_denied",
                InternetSharingException => "sharing_windows_failed",
                _ => "sharing_failed"
            };
            bool stopVpn = code is "sharing_vpn_changed" or "sharing_subnet_conflict";
            if (stopVpn) { CancelDesired(); await StopChildAsync(); }
            sharing.Failed(code);
            Event(stopVpn ? "error" : null, VpnSharingPolicy.Message(code) + (sharing.FailureDetail.Length > 0 ? " " + sharing.FailureDetail : ""), "warning", code);
        }
    }
    public async Task ReleaseSharingAsync(Guid leaseId, RuntimeExpectation expected, bool keepWindowsSettings, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (expected.InstanceId != instanceId || expected.Generation != generation || leaseId == Guid.Empty) throw new RuntimeChangedException();
            if (mobileSharing.Snapshot?.LeaseId == leaseId)
            {
                CancelDesired(); await StopChildAsync();
                await mobileSharing.StopAsync(releaseRecovered: true);
                Event("disconnected", "Мобильная раздача TARVIS остановлена.");
                return;
            }
            if (sharing.Snapshot?.LeaseId != leaseId) throw new RuntimeChangedException();
            // These are explicit recovery actions. Keep the current ICS state
            // and existing guards while stopping the transport; the selected
            // operation then restores owned settings or releases only guards.
            CancelProbe(); CancelDesired(); await StopChildAsync(preserveWindowsSharing: true);
            await VpnSharingLease.PrepareHotspotPowerAsync(hotspotPreparationOwner, false);
            if (state != "disconnected") Event("disconnected", "Подключение остановлено");
            if (keepWindowsSettings) await sharing.ForgetAsync(leaseId); else await sharing.ReleaseAsync(leaseId);
            Event("disconnected", keepWindowsSettings ? "Защита раздачи снята. Текущие настройки Windows сохранены." : "Прежние настройки раздачи Windows восстановлены.");
        }
        catch (Exception error) when (error is not RuntimeChangedException && SharingFailure(error))
        {
            string code = error switch
            {
                VpnSharingException typed => typed.Code,
                InternetSharingException { TimedOut: true } => "sharing_windows_timeout",
                InternetSharingException { WindowsError: unchecked((int)0x80070005) } => "sharing_windows_denied",
                InternetSharingException => "sharing_windows_failed",
                _ => "sharing_guard_failed"
            };
            sharing.Failed(code);
            string detail = error is InternetSharingException system ? $" Код Windows: 0x{system.WindowsError:X8}." : "";
            Event("disconnected", "Возврат к обычной раздаче: " + VpnSharingPolicy.Message(code) + detail, "warning", code);
            throw new VpnSharingException(code);
        }
        finally { gate.Release(); }
    }
}

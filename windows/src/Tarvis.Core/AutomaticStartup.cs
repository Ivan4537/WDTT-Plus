using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class BackgroundStartGuard
{
    public static bool CanStart(RuntimeExpectation expected, ServiceSnapshot current, bool hasDesired) =>
        expected.InstanceId != Guid.Empty && expected.Generation >= 0 && expected.InstanceId == current.InstanceId &&
        expected.Generation == current.Generation && !hasDesired && current.State is ("disconnected" or "error" or "vpn_conflict");
}

public static class AutomaticStartupProfile
{
    public static string Problem(ProfileStore store)
    {
        store.Validate();
        var profile = store.Profiles[store.SelectedSlot];
        string missing = ConnectionPresentation.Missing(profile, requireHashes: true);
        if (missing.Length > 0) return missing;
        try { _ = Start(store); return ""; }
        catch (ArgumentException) { return "Проверьте и сохраните параметры подключения, DNS и маршрутизации выбранного профиля."; }
    }
    // Only connection settings participate. Access-check timestamps and other
    // presentation refreshes must not cancel a valid start. No secrets are logged.
    public static string Identity(ProfileStore store)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Start(store), PipeProtocol.Json);
        try { return Convert.ToHexString(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private static StartRequest Start(ProfileStore store) => store.Profiles[store.SelectedSlot].Managed
        ? RuntimeSettings.CreateManagedStart(store, store.SelectedSlot) : RuntimeSettings.CreateStart(store, store.SelectedSlot);
}

public sealed record AutomaticStartupResult(bool Connected, string Code, string Message = "", bool Informational = false);

// Exactly one conditional connect is allowed. Losing its reply never repeats a
// mutation: status polling determines the outcome instead. Timing is injectable
// so unavailable services and interleavings can be tested without real delays.
public sealed class AutomaticStartupConnection(
    Func<CancellationToken, Task<RpcResponse>> read,
    Func<CancellationToken, Task<StartRequest>> prepare,
    Func<StartRequest, RuntimeExpectation, CancellationToken, Task<RpcResponse>> connect,
    Func<bool> current,
    TimeProvider? clock = null,
    Func<TimeSpan, CancellationToken, Task>? pause = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly Func<TimeSpan, CancellationToken, Task> delay = pause ?? ((duration, token) => Task.Delay(duration, token));
    private int used;
    private string requestedMode = "";
    public async Task<AutomaticStartupResult> RunAsync(int slot, CancellationToken token, string mode = "")
    {
        if (Interlocked.Exchange(ref used, 1) != 0) throw new InvalidOperationException("Startup is one-shot");
        requestedMode = mode;
        long began = time.GetTimestamp();
        ServiceSnapshot? initial = null;
        while (time.GetElapsedTime(began) < TimeSpan.FromSeconds(30))
        {
            Check(token);
            RpcResponse? reply = null;
            try { reply = await read(token); }
            catch (LocalServiceAccessException error) { return Failed(error.Code); }
            catch (IOException) { }
            catch (TimeoutException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            Check(token);
            if (reply is { Ok: false }) return Failed(reply.Code);
            if (reply?.Snapshot is { InstanceId: var id } value && id != Guid.Empty) { initial = value; break; }
            await delay(TimeSpan.FromSeconds(1), token);
        }
        if (initial == null) return Failed("service_unavailable");
        if (initial.State == "other_user_active") return Failed("other_windows_user");
        Check(token);
        if (initial.State is not ("disconnected" or "error" or "vpn_conflict"))
        {
            if (initial.Slot != slot || initial.State == "checking_hashes" || ModeChanged(initial)) return Failed("connection_active");
            // Observe the already running selected profile; never restart it.
            return await ObserveAsync(slot, initial, initial.InstanceId, initial.Generation - 1, token);
        }
        var expected = new RuntimeExpectation(initial.InstanceId, initial.Generation);
        var start = await prepare(token); Check(token);
        if (start.Slot != slot || start.ConfirmRemoteDisconnect || requestedMode.Length > 0 && start.Mode != requestedMode) return Failed("profile_changed");
        ServiceSnapshot? accepted = null;
        RpcResponse? connectedReply = null;
        try { connectedReply = await connect(start, expected, token); }
        catch (LocalServiceAccessException error) { return Failed(error.Code); }
        catch (IOException) { /* The command may have arrived. Do not retry. */ }
        catch (TimeoutException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        Check(token);
        if (connectedReply is { Ok: false }) return Failed(connectedReply.Code);
        accepted = connectedReply?.Snapshot;
        return await ObserveAsync(slot, accepted, expected.InstanceId, expected.Generation, token);
    }
    private async Task<AutomaticStartupResult> ObserveAsync(int slot, ServiceSnapshot? latest, Guid instance, long before, CancellationToken token)
    {
        long began = time.GetTimestamp();
        while (time.GetElapsedTime(began) < TimeSpan.FromSeconds(90))
        {
            Check(token);
            if (latest != null)
            {
                if (latest.InstanceId != instance) return Failed("service_restarted");
                if (latest.Generation > before)
                {
                    if (latest.Slot != slot || ModeChanged(latest)) return Failed("runtime_changed");
                    if (latest.State is "vpn_ready" or "proxy_ready")
                        return TrafficAvailability.Blocked(latest.TrafficStatus)
                            ? new(false, "traffic_blocked", TrafficAvailability.Message(latest.TrafficStatus)!) : new(true, "ready");
                    if (latest.PendingCaptchas > 0 || latest.State == "user_interaction_required") return Failed("interaction_required");
                    if (latest.State == "trusted_network") return new(false, "trusted_network", "VPN отложен: компьютер находится в доверенной сети.", true);
                    if (latest.State == "error") return Failed("connection_failed");
                    if (latest.State == "vpn_conflict") return Failed("other_vpn_active");
                    if (latest.State == "disconnected") return Failed("runtime_changed");
                }
            }
            await delay(TimeSpan.FromSeconds(1), token); Check(token);
            RpcResponse? reply = null;
            try { reply = await read(token); }
            catch (LocalServiceAccessException error) { return Failed(error.Code); }
            catch (IOException) { }
            catch (TimeoutException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            Check(token);
            if (reply is { Ok: false }) return Failed(reply.Code);
            if (reply?.Snapshot != null) latest = reply.Snapshot;
        }
        return latest?.State is "waiting_network" or "suspended"
            ? new(false, "waiting_network", "Подключение ожидает сеть или пробуждение компьютера и продолжится автоматически.", true)
            : Failed("start_not_confirmed");
    }
    private bool ModeChanged(ServiceSnapshot value) => requestedMode.Length > 0 && value.Mode != requestedMode;
    private void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!current()) throw new OperationCanceledException("Startup context changed", token);
    }
    public static AutomaticStartupResult Failed(string code) => new(false, code, code switch {
        "service_unavailable" => "Служба подключения недоступна. Откройте TARVIS и проверьте её состояние.",
        "remote_management_active" => "VPN требует подтверждения из-за удалённого доступа. Откройте TARVIS и подключитесь вручную.",
        "connection_active" => "Уже выполняется другое подключение или проверка. Выбранный профиль автоматически не запущен.",
        "runtime_changed" or "profile_changed" => "Профиль или подключение изменились. Фоновый запуск отменён.",
        "service_restarted" => "Служба перезапущена во время подключения. Откройте TARVIS и повторите запуск.",
        "interaction_required" => "Для подключения требуется CAPTCHA. Откройте TARVIS, чтобы продолжить.",
        "start_not_confirmed" => "Служба не подтвердила готовность подключения. Откройте TARVIS и проверьте состояние.",
        "connection_failed" => "Подключиться не удалось. Откройте TARVIS: причина и доступные действия показаны в окне подключения.",
        _ => StatusText.Error(code)
    });
}

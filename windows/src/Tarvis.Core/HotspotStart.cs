using System.Diagnostics;

namespace Tarvis.Core;

public sealed record HotspotStartResult(string Status, string State, bool StartedByUs);

public enum HotspotRecovery { Wait, Retry, Failed }

public static class HotspotStart
{
    public static HotspotRecovery AfterIcsRestart(string state, uint originalProcess, uint runningProcess,
        bool hasBinding, bool alreadyRetried, TimeSpan timeLeft)
    {
        if (state != "Off" || originalProcess == 0 || runningProcess == 0 || originalProcess == runningProcess)
            return HotspotRecovery.Wait;
        // Leave an existing guard to the normal stop path. Keep time for the
        // second start and the same ten-second network validation as before.
        return hasBinding || alreadyRetried || timeLeft < TimeSpan.FromSeconds(20)
            ? HotspotRecovery.Failed : HotspotRecovery.Retry;
    }

    // One request only. The WinRT reply is not the operational state (including
    // Unknown). Wait for Windows to settle, without restarting an existing change.
    public static async Task<HotspotStartResult> RunAsync(Func<string> readState, Func<Task<string>> start,
        TimeSpan? settleTimeout = null, TimeSpan? interval = null, TimeSpan? stableFor = null,
        Action<string>? observe = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string before = readState();
        if (before == "On") return new("AlreadyOn", before, false);
        bool requested = before != "InTransition";
        string status = requested ? await start() : "OperationInProgress";
        var watch = Stopwatch.StartNew();
        string previous = "";
        TimeSpan sinceChange = TimeSpan.Zero;
        var stability = stableFor ?? TimeSpan.FromSeconds(1);
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            string state = readState();
            if (state != previous) { previous = state; sinceChange = watch.Elapsed; observe?.Invoke(state); }
            bool stable = watch.Elapsed - sinceChange >= stability;
            if (state == "On" && stable) return new(status, state, requested && status == "Success");
            if (state == "Off" && stable && (!requested || status is not ("Success" or "OperationInProgress" or "AlreadyOn" or "Unknown")))
                return new(status, state, false);
            // Unknown is not a final failure. Radio/driver initialization may
            // spend several seconds in Off before the first transition.
            if (watch.Elapsed >= (settleTimeout ?? TimeSpan.FromSeconds(30)))
                return new(status, state == "On" ? "InTransition" : state, false);
            await Task.Delay(interval ?? TimeSpan.FromMilliseconds(200), cancellationToken);
        } while (true);
    }
    public static string FailureMessage(string status, string state) => status switch
    {
        "WiFiDeviceOff" => "Wi-Fi выключен. Включите Wi-Fi в параметрах Windows и повторите запуск хот-спота.",
        "BluetoothDeviceOff" => "Bluetooth выключен. Проверьте способ раздачи в параметрах хот-спота Windows.",
        "MobileBroadbandDeviceOff" => "Модем выключен. Проверьте источник интернета в параметрах хот-спота Windows.",
        "NetworkLimitedConnectivity" => "Windows не подтвердила доступ в интернет у источника хот-спота. Проверьте выбранное подключение в его параметрах.",
        "RadioRestriction" or "BandInterference" => "Windows не может включить хот-спот на выбранном диапазоне Wi-Fi. Проверьте диапазон в его параметрах.",
        "EntitlementCheckTimeout" or "EntitlementCheckFailure" => "Windows не подтвердила разрешение оператора на раздачу. Проверьте источник интернета в параметрах хот-спота.",
        _ when state == "InTransition" => "Windows ещё меняет состояние хот-спота. Дождитесь завершения и обновите сети.",
        _ => "Windows не включила хот-спот. Попробуйте включить его в параметрах Windows."
    };
}

public sealed record HotspotStopResult(string Status, string State);

public static class HotspotStop
{
    public static async Task<HotspotStopResult> RunAsync(Func<string> readState, Func<Task<string>> stop,
        TimeSpan? settleTimeout = null, TimeSpan? interval = null, TimeSpan? stableFor = null, Action<string>? observe = null)
    {
        string before = readState();
        if (before == "Off") return new("AlreadyOff", before);
        bool requested = before != "InTransition";
        string status = requested ? await stop() : "OperationInProgress";
        var watch = Stopwatch.StartNew();
        string previous = "";
        TimeSpan sinceChange = TimeSpan.Zero;
        var stability = stableFor ?? TimeSpan.FromSeconds(1);
        do
        {
            string state = readState();
            if (state != previous) { previous = state; sinceChange = watch.Elapsed; observe?.Invoke(state); }
            if (!requested && state == "On" && watch.Elapsed - sinceChange >= stability)
            {
                // A start already in flight can finish after cancellation.
                // Wait for it, then send the requested stop exactly once.
                status = await stop(); requested = true; previous = "";
                continue;
            }
            if (state == "Off" && watch.Elapsed - sinceChange >= stability) return new(status, state);
            if (state == "On" && watch.Elapsed - sinceChange >= stability && status is not ("Success" or "OperationInProgress" or "Unknown"))
                return new(status, state);
            if (watch.Elapsed >= (settleTimeout ?? TimeSpan.FromSeconds(20)))
                return new(status, state == "Off" ? "InTransition" : state);
            await Task.Delay(interval ?? TimeSpan.FromMilliseconds(200));
        } while (true);
    }
}

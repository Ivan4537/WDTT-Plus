using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Service;

internal sealed partial class TransportRuntime
{
    private readonly VkTurnQueue vkTurns = new();
    private long hashCheckAvailableAt;
    public VkTurnPrompt? VkTurn()
    { lock (stateLock) return vkTurns.First(DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }
    public async Task CompleteVkTurnAsync(VkTurnAnswer answer, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            string line;
            lock (stateLock)
            {
                if (disposed || process is not { HasExited: false } || desired?.VkAuthorized != true || !networkLifecycle.Available ||
                    state is "error" or "user_interaction_required") throw new RuntimeChangedException();
                line = vkTurns.Take(answer, instanceId, generation, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ?? throw new RuntimeChangedException();
            }
            await process!.StandardInput.WriteLineAsync(line.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            string code = VkTurnQueue.ErrorCode(answer.Payload);
            if (code.Length > 0) Event(null, VkAccountPolicy.Message(code), "warning", "vk_account_" + code);
        }
        finally { gate.Release(); }
    }
    public async Task DisconnectCurrentAsync(RuntimeExpectation expected, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            lock (stateLock)
                if (expected.InstanceId != instanceId || expected.Generation != generation) throw new RuntimeChangedException();
            mobileSharing.CancelPending(); CancelProbe(); CancelDesired();
            lock (stateLock) { hashProgress.Interrupt("cancelled"); transportPath = ""; pathSamples.Reset(); }
            await StopChildAsync();
            await Tarvis.Platform.VpnSharingLease.PrepareHotspotPowerAsync(hotspotPreparationOwner, false);
            Event("disconnected", "Подключение остановлено");
        }
        finally { gate.Release(); }
    }
}

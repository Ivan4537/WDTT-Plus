using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class TrustedNetworks
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    // WinUI TextBox возвращает CR; файлы/CLI могут использовать LF или CRLF.
    // Разделяем строки, сохраняя значимые пробелы и регистр самого SSID.
    public static string[] ParseLines(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    public static bool ValidSsid(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Any(char.IsControl) || value.Contains('\uFFFD')) return false;
        try { return Utf8.GetByteCount(value) <= 32; }
        catch (EncoderFallbackException) { return false; }
    }
    public static void Validate(TrustedNetworkOptions value)
    {
        if (value == null || value.Ssids == null || value.Ssids.Length > 32 || value.Enabled && value.Ssids.Length == 0 ||
            value.Ssids.Any(x => !ValidSsid(x)) || value.Ssids.Distinct(StringComparer.Ordinal).Count() != value.Ssids.Length)
            throw new ArgumentException("Invalid trusted Wi-Fi settings");
    }
    public static bool Matches(TrustedNetworkOptions options, string? ssid) =>
        options.Enabled && ValidSsid(ssid) && options.Ssids.Contains(ssid, StringComparer.Ordinal);

    // Свежая проверка не разрешает подменить сохранённое намерение подключения.
    public static bool SameStart(StartRequest before, StartRequest after)
    {
        string Identity(StartRequest value) => JsonSerializer.Serialize(new { value.Slot, value.Connection, value.Workers,
            value.Mode, value.ProxyPort, value.StreamOnly, value.Sni, value.DeviceId, value.Options, value.Routing,
            value.TrustedNetworks, value.ManagedProfile, value.VkTeams, value.TeamsProfileId, value.VkAuthorized, value.VkAccountScope }, PipeProtocol.Json);
        return Identity(before) == Identity(after);
    }
}

public enum TrustedNetworkAction { None, Stop, WaitTrusted, WaitNetwork, WaitSleep, Resume, Authorize }

// Вызывается под последовательным gate службы. Сетевые/питательные события
// инвалидируют билет, чтобы запоздавшая проверка доступа не запускала VPN.
public sealed class TrustedNetworkLifecycle
{
    public bool Waiting { get; private set; }
    public Guid Ticket { get; private set; }
    public void Reset() { Waiting = false; Ticket = Guid.Empty; }
    public TrustedNetworkAction Observe(bool sleeping, bool online, bool trusted, bool authorizationRequired)
    {
        if (!sleeping && online && trusted)
        {
            bool stop = !Waiting; Waiting = true; Ticket = Guid.Empty;
            return stop ? TrustedNetworkAction.Stop : TrustedNetworkAction.WaitTrusted;
        }
        if (!Waiting) return TrustedNetworkAction.None;
        if (sleeping) { Ticket = Guid.Empty; return TrustedNetworkAction.WaitSleep; }
        if (!online) { Ticket = Guid.Empty; return TrustedNetworkAction.WaitNetwork; }
        if (!authorizationRequired) return TrustedNetworkAction.Resume;
        if (Ticket == Guid.Empty) Ticket = Guid.NewGuid();
        return TrustedNetworkAction.Authorize;
    }
    public bool Accept(Guid ticket) => Waiting && Ticket != Guid.Empty && ticket == Ticket;
}

// Общий путь восстановления для GUI и CLI. Служба сверяет одноразовый билет
// ещё раз под gate после сетевой проверки; ручное Disconnect побеждает гонку.
public static class TrustedNetworkResume
{
    public static async Task<RpcResponse> RestoreAsync(ServiceSnapshot snapshot, IProfileVault vault, ManagedProfiles? managed,
        Func<RpcRequest, CancellationToken, Task<RpcResponse>> rpc, bool confirmRemote = false, CancellationToken token = default)
    {
        if (snapshot.State != "trusted_resume_required" || snapshot.InstanceId == Guid.Empty || snapshot.TrustedResumeTicket == Guid.Empty || snapshot.Slot is not (>= 0 and <= 2))
            throw new ProfileEditException("Нет ожидающего восстановления VPN после доверенной сети.");
        int slot = snapshot.Slot.Value;
        var start = managed != null ? await managed.PrepareStartAsync(slot, token, forceAccess: true) : RuntimeSettings.CreateStart(vault.Load(), slot);
        token.ThrowIfCancellationRequested();
        start.ConfirmRemoteDisconnect = confirmRemote;
        return await rpc(new() { Operation = "resume_trusted", Start = start, Resume = new(snapshot.InstanceId, snapshot.TrustedResumeTicket) }, token);
    }
}

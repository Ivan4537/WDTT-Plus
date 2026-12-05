using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed class ServerRestorePlan
{
    internal AdminBackupSnapshot Snapshot { get; }
    internal DeployInspection Installation { get; }
    internal string Configuration { get; }
    internal string Target { get; }
    internal string PayloadHash { get; }
    public string Digest { get; }
    public int PreviousClients { get; }
    internal ServerRestorePlan(AdminBackupSnapshot snapshot, DeployInspection installation, string configuration, string target, string payloadHash, string digest, int clients)
    { Snapshot = snapshot; Installation = installation; Configuration = configuration; Target = target; PayloadHash = payloadHash; Digest = digest; PreviousClients = clients; }
    public int RestoredClients => Snapshot.ClientCount;
    public string Describe() => $"Клиентов сейчас: {PreviousClients}; в копии: {RestoredClients}; устройств/истории в копии: {Snapshot.DeviceCount}.\n" +
        "Будут заменены база и ключи WireGuard, включая главный пароль и привязки устройств. " +
        (Snapshot.HasOutbound ? "Профиль выходного IP будет взят из копии. " : "Текущий профиль выходного IP сохраняется. ") +
        (Snapshot.HasPolicy ? "Расписание и лимит хранения копий будут взяты из копии; дальнейшее резервное копирование может удалить старые копии по этому лимиту. " : "Текущее расписание копий сохраняется. ") +
        "\nБинарник, unit, порты службы и прочие файлы сохраняются. Восстановление не удаляет существующие копии. Подключения прервутся; подключения владельца могут потребовать новых настроек. " +
        "Перед заменой сохраняется вся установка для отката. Служба и автозапуск возвращаются в прежнее состояние." +
        (Snapshot.SourceHost.Length > 0 ? $"\nИсточник файла: {Snapshot.SourceHost}. Публичный адрес и настройки в базе также берутся из копии." : "");
    public override string ToString() => "ServerRestorePlan [protected]";
}
public sealed class ServerRestoreResult
{
    public required ServerAccess Access { get; init; }
    public override string ToString() => "ServerRestoreResult [protected]";
}

public sealed class ServerRestore(IDeployTransport transport, AdminClient admin)
{
    private static string Identity(ServerAccess access) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(access))));
    private static (DeployInspection Installation, string Configuration) Parse(string output)
    {
        if (output.Trim() == "WDTT_RESTORE_BLOCKED=platform") throw new ProfileEditException("Для восстановления нужен Linux-сервер x86-64. Выбранный сервер использует другую систему или архитектуру. Данные сервера не менялись.");
        if (output.Trim() == "WDTT_RESTORE_BLOCKED=python") throw new ProfileEditException("Для безопасной проверки восстановления на сервере нужен Python 3. Установите его средствами Linux. Данные сервера не менялись.");
        if (output.Trim() == "WDTT_RESTORE_BLOCKED=binary_links") throw new ProfileEditException("Проверка SSH выполнена. У /usr/local/bin/wdtt-server есть дополнительные жёсткие ссылки. Для безопасного восстановления сначала нужна отдельная обычная копия бинарника по этому пути. Восстановление остановлено; данные сервера не менялись.");
        if (output.Trim() == "WDTT_RESTORE_BLOCKED=mount") throw new ProfileEditException("Конфигурация, бинарник или unit сервера находятся в отдельной точке монтирования. Автоматическое восстановление не может гарантировать откат; данные сервера не менялись.");
        string[] lines = output.Trim().Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Length != 2 || !Regex.IsMatch(lines[1], @"\AWDTT_RESTORE_V1\|[0-9a-f]{64}\z")) throw new AdminException("invalid_response");
        return (DeployInspection.Parse(lines[0]), lines[1][16..]);
    }
    public async Task<ServerRestorePlan> PrepareStoredAsync(ServerAccess access, string id, CancellationToken token = default)
    {
        access = Detached(access);
        await using var session = await transport.OpenAsync(access, token);
        var current = Parse(await session.RunAsync(RestoreScripts.Inspect(), false, token));
        RequireCompatible(current.Installation);
        var snapshot = (await admin.RunAsync(access, ReadOperation(AdminOperation.StoredBackup("backup-export", id), current.Installation.Active), token)).Snapshot!;
        return await PrepareAsync(access, snapshot, token);
    }
    public async Task<ServerRestorePlan> PrepareAsync(ServerAccess access, AdminBackupSnapshot snapshot, CancellationToken token = default)
    {
        access = Detached(access); byte[] payload = snapshot.RestorePayload(); string hash;
        try { hash = Convert.ToHexStringLower(SHA256.HashData(payload)); }
        finally { CryptographicOperations.ZeroMemory(payload); }
        await using var session = await transport.OpenAsync(access, token);
        var current = Parse(await session.RunAsync(RestoreScripts.Inspect(), false, token));
        RequireCompatible(current.Installation);
        var live = await admin.RunAsync(access, ReadOperation(AdminOperation.List(), current.Installation.Active), token);
        if (live.ServerVersion != DeployContract.ServerVersionText) throw new ProfileEditException("Сервер не подтвердил совместимый контракт восстановления.");
        string target = Identity(access);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{target}\n{current.Installation.Fingerprint}\n{current.Configuration}\n{hash}")));
        return new(snapshot, current.Installation, current.Configuration, target, hash, digest, live.Clients.Count);
    }
    public async Task<ServerRestoreResult> ApplyAsync(ServerAccess access, ServerRestorePlan plan, string confirmation, CancellationToken token = default)
    {
        access = Detached(access);
        if (confirmation != plan.Digest || plan.Target != Identity(access)) throw new ProfileEditException("Подтверждение относится к другому плану или SSH-доступу. Подготовьте восстановление заново.");
        byte[] payload = plan.Snapshot.RestorePayload();
        if (Convert.ToHexStringLower(SHA256.HashData(payload)) != plan.PayloadHash) { CryptographicOperations.ZeroMemory(payload); throw new InvalidDataException(); }
        var restored = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(access))!;
        restored.MainPassword = plan.Snapshot.RestoredMainPassword;
        try { restored.Validate(); } catch { CryptographicOperations.ZeroMemory(payload); throw; }
        string stage = "/var/tmp/wdtt-plus-restore-" + Guid.NewGuid().ToString("N"), attempt = Guid.NewGuid().ToString("D");
        bool dispatched = false, committed = false, staging = false;
        (DeployInspection Installation, string Configuration)? checkedState = null;
        try
        {
            await using var session = await transport.OpenAsync(access, token);
            var current = Parse(await session.RunAsync(RestoreScripts.Inspect(), false, token));
            if (current.Installation != plan.Installation || current.Configuration != plan.Configuration)
                throw new ProfileEditException("Состояние сервера изменилось после просмотра плана. Подготовьте восстановление заново.");
            staging = true;
            await session.UploadAsync(stage, new Dictionary<string, byte[]> { ["payload.json"] = payload }, token);
            token.ThrowIfCancellationRequested(); dispatched = true;
            if ((await session.RunAsync(RestoreScripts.Apply(attempt, stage, plan.Installation.Fingerprint, plan.Configuration, plan.PayloadHash), true, token)).Trim() != "WDTT_RESTORE_APPLY=ok")
                throw new AdminException("uncertain");
            // The command verifies each restored byte before restart. Confirm
            // the new admin credential through the existing server API, too.
            await ConfirmHealthAsync(restored, plan.Installation.Active, token);
            checkedState = Parse(await session.RunAsync(RestoreScripts.Inspect(), false, token));
            var after = checkedState.Value.Installation;
            if (after.Owner != "app" || after.Version != DeployContract.ServerVersionText || after.BinaryHash != plan.Installation.BinaryHash ||
                after.UnitHash != plan.Installation.UnitHash || after.Active != plan.Installation.Active || after.Enabled != plan.Installation.Enabled || after.Transaction != "applying")
                throw new AdminException("uncertain");
            if ((await session.RunAsync(RestoreScripts.Commit(attempt, after.BinaryHash, after.UnitHash, checkedState.Value.Configuration), true, token)).Trim() != "WDTT_RESTORE_COMMIT=ok")
                throw new AdminException("uncertain");
            committed = true;
            if ((await session.RunAsync(DeployScripts.Recovery(attempt, true), true, token)).Trim() != "WDTT_DEPLOY_FINALIZE=ok") throw new AdminException("uncertain");
            return new() { Access = restored };
        }
        catch (Exception) when (dispatched)
        {
            using var recovery = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await using var peer = await transport.OpenAsync(access, recovery.Token);
                var after = Parse(await peer.RunAsync(RestoreScripts.Inspect(), false, recovery.Token));
                if (checkedState is { } proven && after.Configuration == proven.Configuration &&
                    after.Installation.BinaryHash == plan.Installation.BinaryHash && after.Installation.UnitHash == plan.Installation.UnitHash &&
                    after.Installation.Active == plan.Installation.Active && after.Installation.Enabled == plan.Installation.Enabled &&
                    (after.Installation.Transaction == "committed" || committed && after.Installation.Transaction == "none"))
                {
                    if (after.Installation.Transaction == "committed" &&
                        (await peer.RunAsync(DeployScripts.Recovery(attempt, true), true, recovery.Token)).Trim() != "WDTT_DEPLOY_FINALIZE=ok") throw new InvalidDataException();
                    var confirmed = await admin.RunAsync(restored, ReadOperation(AdminOperation.List(), plan.Installation.Active), recovery.Token);
                    if (confirmed.ServerVersion != DeployContract.ServerVersionText) throw new InvalidDataException();
                    return new() { Access = restored };
                }
                if (after.Installation.Transaction != "none")
                {
                    if ((await peer.RunAsync(DeployScripts.Recovery(attempt, false), true, recovery.Token)).Trim() != "WDTT_DEPLOY_ROLLBACK=ok") throw new InvalidDataException();
                    after = Parse(await peer.RunAsync(RestoreScripts.Inspect(), false, recovery.Token));
                }
                if (after.Installation != plan.Installation || after.Configuration != plan.Configuration) throw new InvalidDataException();
            }
            catch { throw new AdminException("uncertain"); }
            throw new ProfileEditException("Восстановление остановлено. Прежние данные и состояние службы сохранены или возвращены. Подготовьте новый план перед следующей попыткой.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            if (staging) try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await using var peer = await transport.OpenAsync(access, cleanup.Token);
                await peer.RunAsync($"set -e\n[ ! -L {DeployScripts.Quote(stage)} ] && [ -d {DeployScripts.Quote(stage)} ] && [ \"$(stat -c %u {DeployScripts.Quote(stage)})\" = \"$(id -u)\" ] && rm -rf -- {DeployScripts.Quote(stage)}\n", true, cleanup.Token);
            }
            catch { }
        }
    }
    private static AdminOperation ReadOperation(AdminOperation operation, bool active) => active ? operation : operation.ForStoppedServer();
    private static void RequireCompatible(DeployInspection installation)
    {
        if (installation.Owner != "app" || installation.Version != DeployContract.ServerVersionText || installation.Transaction != "none")
            throw new ProfileEditException($"Для восстановления нужен сервер v{DeployContract.ServerVersion}, установленный TARVIS, без незавершённой операции. Для ручной установки используйте её собственное восстановление; для незавершённой операции — раздел «Установка сервера».");
    }
    private async Task ConfirmHealthAsync(ServerAccess access, bool active, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            try
            {
                if ((await admin.RunAsync(access, ReadOperation(AdminOperation.List(), active), deadline.Token)).ServerVersion != DeployContract.ServerVersionText) throw new AdminException("uncertain");
                return;
            }
            catch (AdminException error) when (error.Code is "connection" or "server_unavailable" && !deadline.IsCancellationRequested)
            { await Task.Delay(500, deadline.Token); }
        }
    }
    private static ServerAccess Detached(ServerAccess access)
    {
        var copy = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(access))!; copy.Validate(); return copy;
    }
    public static void SaveAccess(IProfileVault vault, int slot, ServerAccess previous, ServerRestoreResult result)
    {
        var latest = vault.Load();
        if (slot is < 0 or > 2 || latest.Profiles[slot].Managed || latest.Profiles[slot].Server is not { } current || Identity(current) != Identity(previous))
            throw new ProfileEditException("Сервер восстановлен, но локальный SSH-профиль изменился. Сохраните доступ с главным паролем из копии; другие локальные профили не менялись.");
        latest.Profiles[slot].Server = result.Access;
        try { vault.Save(latest); }
        catch { throw new ProfileEditException("Сервер восстановлен, но сохранить его главный пароль в локальном хранилище не удалось. Повторно сохраните SSH-доступ с главным паролем из копии."); }
    }
}

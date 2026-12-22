using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Core;

namespace Tarvis.Admin;

public static class DeployContract
{
    public const int ServerVersion = 23;
    public static string ServerVersionText => ServerVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record DeployInspection(string Owner, string Version, string BinaryHash, string UnitHash, bool Active, bool Enabled, string Transaction, string Fingerprint)
{
    public string Target { get; init; } = "";
    public bool MayDeploy => Transaction == "none" && (Owner is "empty" or "preserved" || (Owner is "app" or "legacy") && int.TryParse(Version, out int version) && version > 0 && version <= DeployContract.ServerVersion);
    public bool MayReinstall => MayDeploy && Owner is "app" or "preserved";
    public string Describe() => $"Управление: {Owner switch { "app" => "совместимые приложения Android / Windows", "legacy" => "старая совместимая установка приложения", "preserved" => "сохранённые данные приложения без службы", "standalone" => "ручной установщик (для перехода используйте handoff-android)", "empty" => "TARVIS не установлен", _ => "не подтверждено" }}\nВерсия: {Version}; служба: {(Active ? "работает" : "остановлена")}; автозапуск: {(Enabled ? "включён" : "выключен")}\nНезавершённая операция: {TransactionText}";
    public string TransactionText => Transaction switch
    {
        "none" => "нет",
        "invalid" => "журнал повреждён; нужна проверка перед продолжением",
        "preparation_incomplete" => "подготовка прервана",
        "prepared" => "подготовлена, ожидает завершения",
        "applying" => "изменения ещё не завершены",
        "rolling_back" => "возврат прежнего состояния ещё не завершён",
        "committed" => "изменения сохранены; осталось завершить проверку и очистку",
        _ => "состояние не подтверждено"
    };
    public static DeployInspection Parse(string output)
    {
        if (output.Trim() == "WDTT_DEPLOY_BLOCKED=platform") throw new ProfileEditException("Для установки и обновления нужен Linux-сервер x86-64. Выбранный сервер использует другую систему или архитектуру. Данные сервера не менялись.");
        if (output.Trim() == "WDTT_DEPLOY_BLOCKED=binary_links") throw new ProfileEditException("Проверка SSH выполнена. У /usr/local/bin/wdtt-server есть дополнительные жёсткие ссылки. Сначала нужна отдельная обычная копия бинарника по этому пути: изменение общего файла может затронуть его другие имена. Автоматическое обновление остановлено; данные сервера не менялись.");
        if (output.Trim() == "WDTT_DEPLOY_BLOCKED=mount") throw new ProfileEditException("Конфигурация, бинарник или unit сервера находятся в отдельной точке монтирования. Автоматическое обновление не может гарантировать откат; данные сервера не менялись.");
        if (output.Trim() == "WDTT_DEPLOY_BLOCKED=python") throw new ProfileEditException("Для безопасной проверки точек монтирования на сервере нужен Python 3. Установите его средствами Linux; приложение пакеты не устанавливает и данные сервера не меняло.");
        string[] fields = output.Trim().Split('|');
        if (fields.Length != 9 || fields[0] != "WDTT_DEPLOY_V1" || fields[1] is not ("empty" or "app" or "legacy" or "preserved" or "standalone" or "unknown") ||
            !Regex.IsMatch(fields[2], @"\A(?:unknown|[0-9]{1,6})\z") || !HashOrNone(fields[3]) || !HashOrNone(fields[4]) ||
            fields[5] is not ("0" or "1") || fields[6] is not ("0" or "1") ||
            fields[7] is not ("none" or "invalid" or "preparation_incomplete" or "prepared" or "applying" or "rolling_back" or "committed") ||
            !Regex.IsMatch(fields[8], @"\A[0-9a-f]{64}\z")) throw new AdminException("invalid_response");
        return new(fields[1], fields[2], fields[3], fields[4], fields[5] == "1", fields[6] == "1", fields[7], fields[8]);
    }
    private static bool HashOrNone(string value) => Regex.IsMatch(value, @"\A(?:none|[0-9a-f]{64})\z");
}

public sealed class DeployBundle
{
    public required byte[] Binary { get; init; }
    public required string Hash { get; init; }
    public static DeployBundle Load(string directory)
    {
        string file = Path.Combine(directory, "wdtt-server"), manifest = Path.Combine(directory, "wdtt-server.sha256");
        if (new FileInfo(file).Length is < 64 or > 64 * 1024 * 1024 || new FileInfo(manifest).Length > 100 ||
            (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(manifest) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        byte[] bytes = File.ReadAllBytes(file); string expected = File.ReadAllText(manifest).Trim().ToLowerInvariant();
        // ELF64 little endian, Linux AMD64. Версия проверяется также на сервере.
        if (!bytes.AsSpan(0, 6).SequenceEqual(new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1 }) || bytes[18] != 62 || bytes[19] != 0 ||
            !Regex.IsMatch(expected, @"\A[0-9a-f]{64}\z") || Convert.ToHexStringLower(SHA256.HashData(bytes)) != expected) throw new InvalidDataException();
        return new() { Binary = bytes, Hash = expected };
    }
    public override string ToString() => "DeployBundle [verified binary]";
}

public interface IDeploySession : IAsyncDisposable
{
    Task<string> RunAsync(string script, bool mutating, CancellationToken token);
    Task UploadAsync(string directory, IReadOnlyDictionary<string, byte[]> files, CancellationToken token);
}
public interface IDeployTransport { Task<IDeploySession> OpenAsync(ServerAccess access, CancellationToken token); }

public sealed class ServerDeploy(IDeployTransport transport, AdminClient admin)
{
    public static string[] ValidateSettings(int dtls, int wg, int ssh, string dns)
    {
        if (dtls is < 1 or > 65535 || wg is < 1 or > 65535 || ssh is < 1 or > 65535)
            throw new ProfileEditException("Порты должны быть целыми числами от 1 до 65535.");
        if (dtls == wg) throw new ProfileEditException("Укажите разные UDP-порты для DTLS и WireGuard.");
        string[] addresses = dns.Split(',', StringSplitOptions.TrimEntries);
        if (addresses.Length is < 1 or > 4 || addresses.Any(x => !System.Net.IPAddress.TryParse(x, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ip.Equals(System.Net.IPAddress.Any)))
            throw new ProfileEditException("Укажите от одного до четырёх DNS IPv4 через запятую, например 1.1.1.1,8.8.8.8. URL и IPv6 здесь не поддерживаются.");
        return addresses;
    }
    public async Task<DeployInspection> InspectAsync(ServerAccess access, CancellationToken token = default)
    {
        access = Detached(access);
        await using var session = await transport.OpenAsync(access, token);
        return DeployInspection.Parse(await session.RunAsync(DeployScripts.Inspect(), false, token)) with { Target = Identity(access) };
    }
    private static ServerAccess Detached(ServerAccess access)
    {
        var copy = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(access))!;
        copy.Validate(); return copy;
    }
    private static string Identity(ServerAccess access)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(access);
        try { return Convert.ToHexStringLower(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public async Task<DeployInspection> ApplyAsync(ServerAccess access, DeployInspection plan, DeployBundle bundle, int dtls, int wg, int ssh, string dns, CancellationToken token = default, IProgress<DeployProgress>? progress = null, bool reinstall = false, ServerBotSettings? bot = null)
    {
        access = Detached(access);
        if (plan.Target != Identity(access) || !plan.MayDeploy) throw new ProfileEditException("Установка не разрешена: проверьте владельца и незавершённую транзакцию.");
        if (reinstall && !plan.MayReinstall) throw new ProfileEditException("Полная переустановка разрешена только для подтверждённой установки приложения. Старую совместимую установку сначала обновите с сохранением.");
        string[] addresses = ValidateSettings(dtls, wg, ssh, dns);
        bot?.Validate();
        bundle = new() { Binary = bundle.Binary.ToArray(), Hash = bundle.Hash };
        if (bundle.Binary.Length is < 64 or > 64 * 1024 * 1024 || Convert.ToHexStringLower(SHA256.HashData(bundle.Binary)) != bundle.Hash) throw new InvalidDataException();
        DeployProgress.Report(progress, "connect");
        await using var session = await transport.OpenAsync(access, token);
        DeployProgress.Report(progress, "verify");
        var current = DeployInspection.Parse(await session.RunAsync(DeployScripts.Inspect(), false, token)) with { Target = Identity(access) };
        if (current != plan) throw new ProfileEditException("Состояние сервера изменилось. Выполните проверку и просмотрите новый план.");
        bool fresh = plan.Owner == "empty", restore = plan.Owner == "preserved", newData = fresh || reinstall;
        // Постоянная копия admin API дополняет полную страховочную копию установки.
        if (!fresh && plan.Active)
        {
            DeployProgress.Report(progress, "backup");
            var safety = await admin.RunAsync(access, AdminOperation.CreateBackup(), token);
            if (safety.Backup?.Valid != true) throw new ProfileEditException("Сервер не подтвердил постоянную резервную копию. Обновление остановлено.");
        }
        string attempt = Guid.NewGuid().ToString("D"), stage = "/var/tmp/wdtt-plus-deploy-" + Guid.NewGuid().ToString("N");
        using var resource = typeof(ServerDeploy).Assembly.GetManifestResourceStream("Tarvis.Deploy.sh")!;
        using var reader = new StreamReader(resource, Encoding.UTF8);
        string canonical = await reader.ReadToEndAsync(token);
        if (!canonical.EndsWith("main \"$@\"\n", StringComparison.Ordinal) || !canonical.Contains($"readonly WDTT_SERVER_VERSION=\"{DeployContract.ServerVersion}\"", StringComparison.Ordinal)) throw new InvalidDataException();
        // Загружается существующий Android deploy, а не третий установщик.
        // При preserve сохраняются настройки unit; удаляются только точные устаревшие сетевые hooks.
        string install = $"export WDTT_INSTALL_MODE={(reinstall ? "reset" : fresh ? "fresh" : "preserve")} WDTT_PRESERVE_DATA={(newData ? 0 : 1)}\n" +
            $"export WDTT_STAGED_SERVER={DeployScripts.Quote(stage + "/server")} WDTT_STAGED_DB={DeployScripts.Quote(newData ? stage + "/database.json" : "")}\n" +
            $"export WDTT_DTLS_PORT={dtls} WDTT_WG_PORT={wg} WDTT_SSH_PORT={ssh} WDTT_DNS={DeployScripts.Quote(string.Join(',', addresses))}\n" +
            (!newData && !restore ? $"export WDTT_SERVICE_BASELINE={DeployScripts.Quote("/var/tmp/wdtt-plus-update-backup/wdtt.service")} WDTT_EXPECTED_UNIT={DeployScripts.Quote(stage + "/expected-unit")}\n" : "") +
            (restore && !reinstall ? DeployScripts.RestoreSettings() : "") +
            canonical[..^"main \"$@\"\n".Length] + "\ncheck_root\nrequire_runtime_tools\nvalidate_runtime_limits\nvalidate_deploy_data_mode\nsetup_wdtt_binary\n" +
            (fresh || restore || reinstall ? "setup_wdtt_service\n" : "secure_wdtt_service\n");
        var files = new Dictionary<string, byte[]> { ["server"] = bundle.Binary, ["install.sh"] = Encoding.UTF8.GetBytes(install) };
        files["server-operation"] = DeployOperation.RuntimeBytes();
        files["recovery.sh"] = DeployOperation.Recovery(attempt);
        // Сервер требует обе коллекции даже в пустой базе новой установки.
        if (newData) files["database.json"] = JsonSerializer.SerializeToUtf8Bytes(new { main_password = access.MainPassword, passwords = new Dictionary<string, object>(), devices = new Dictionary<string, object>(), dns = string.Join(',', addresses), default_ports = $"{dtls},{wg},9000", public_ip = access.Host, max_passwords = 50 });
        if (bot != null) files["bot-settings.json"] = JsonSerializer.SerializeToUtf8Bytes(new { admin_id = bot.AdminId, bot_token = bot.Token, disable = bot.Disable });
        bool staging = false, dispatched = false, commitSent = false, recoveryVerified = false;
        DeployInspection? checkedState = null, outcome = null;
        try
        {
            staging = true;
            DeployProgress.Report(progress, "upload");
            await session.UploadAsync(stage, files, token);
            if (reinstall && !plan.Active)
            {
                // Still before any service/data mutation. The bundled helper is
                // now available even on a minimal VPS without an interpreter.
                string verified = (await session.RunAsync(DeployScripts.VerifyResetPassword(access.MainPassword, operationTool: stage + "/server-operation"), false, token)).Trim();
                if (verified == "WDTT_DEPLOY_PASSWORD=invalid") throw new AdminException("main_password");
                if (verified != "WDTT_DEPLOY_PASSWORD=ok") throw new AdminException("invalid_response");
            }
            if (session is IProtectedDeploySession guarded) await guarded.ArmOperationAsync(stage, attempt, token);
            token.ThrowIfCancellationRequested(); dispatched = true;
            DeployProgress.Report(progress, "safety");
            string script = DeployScripts.Apply(attempt, stage, plan.Fingerprint, bundle.Hash, fresh, dtls: dtls, wg: wg, ssh: ssh, reportProgress: progress != null, reinstall: reinstall, botSettings: bot != null);
            string result = session is IDeployProgressSession observed && progress != null
                ? await observed.RunWithProgressAsync(script, true, progress, token)
                : DeployProgressOutput.Result(await session.RunAsync(script, true, token));
            var appliedLines = result.Trim().Split('\n', StringSplitOptions.TrimEntries);
            if (appliedLines.Length != 2 || appliedLines[0] != "WDTT_DEPLOY_APPLY=ok" ||
                !Regex.IsMatch(appliedLines[1], @"\AWDTT_DEPLOY_UNIT_SHA256=[0-9a-f]{64}\z")) throw new AdminException("uncertain");
            string expectedUnitHash = appliedLines[1]["WDTT_DEPLOY_UNIT_SHA256=".Length..];
            DeployProgress.Report(progress, "health");
            await ConfirmHealthAsync(access, fresh || restore || plan.Active, token);
            var healthState = DeployInspection.Parse(await session.RunAsync(DeployScripts.Inspect(), false, token));
            if (healthState.Owner != "app" || healthState.Version != DeployContract.ServerVersionText || healthState.BinaryHash != bundle.Hash || healthState.Transaction != "applying" || healthState.Active != (fresh || restore || plan.Active) || healthState.Enabled != (fresh || restore || plan.Enabled) || healthState.UnitHash != expectedUnitHash) throw new AdminException("uncertain");
            checkedState = healthState; commitSent = true;
            DeployProgress.Report(progress, "commit");
            if ((await session.RunAsync(DeployScripts.Commit(attempt, healthState.Fingerprint), true, token)).Trim() != "WDTT_DEPLOY_COMMIT=ok") throw new AdminException("uncertain");
            // Завершённая копия архивируется, сохраняется для ручного восстановления.
            if ((await session.RunAsync(DeployScripts.Recovery(attempt, finalize: true, fingerprint: healthState.Fingerprint), true, token)).Trim() != "WDTT_DEPLOY_FINALIZE=ok") throw new AdminException("uncertain");
            if (session is IProtectedDeploySession protectedSession) await protectedSession.FinishOperationAsync(attempt, token);
            outcome = healthState with { Transaction = "none", Target = Identity(access) };
        }
        catch (Exception error) when (dispatched && error is not AdminException { Code: "host_key" })
        {
            // Единственная попытка восстановления своей транзакции, никогда повтор install.
            try
            {
                using var recovery = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await using var peer = await transport.OpenAsync(access, recovery.Token);
                if (peer is IProtectedDeploySession)
                    await peer.RunAsync($"{DeployScripts.Quote(DeployOperation.Runtime)} recover {DeployScripts.Quote(attempt)}\n", true, recovery.Token);
                var after = DeployInspection.Parse(await peer.RunAsync(DeployScripts.Inspect(), false, recovery.Token));
                if (commitSent && checkedState is { } proven && after == (proven with { Transaction = after.Transaction }) && after.Transaction is "committed" or "none")
                {
                    await ConfirmHealthAsync(access, fresh || restore || plan.Active, recovery.Token);
                    if ((await peer.RunAsync(DeployScripts.Recovery(attempt, true, fingerprint: proven.Fingerprint), true, recovery.Token)).Trim() != "WDTT_DEPLOY_FINALIZE=ok") throw new InvalidDataException();
                    if (peer is IProtectedDeploySession protectedPeer) await protectedPeer.FinishOperationAsync(attempt, recovery.Token, reconciled: true);
                    DeployProgress.Report(progress, "complete");
                    recoveryVerified = true;
                    return proven with { Transaction = "none", Target = Identity(access) };
                }
                // A committed operation is never a candidate for automatic
                // rollback, including when its current state cannot be proven.
                if (after.Transaction == "committed") throw new InvalidDataException();
                if (after.Transaction != "none")
                {
                    DeployProgress.Report(progress, "rollback");
                    if ((await peer.RunAsync(DeployScripts.Recovery(attempt, finalize: false), true, recovery.Token)).Trim() != "WDTT_DEPLOY_ROLLBACK=ok") throw new InvalidDataException();
                    after = DeployInspection.Parse(await peer.RunAsync(DeployScripts.Inspect(), false, recovery.Token));
                }
                if (after != (plan with { Target = "" })) throw new InvalidDataException();
                recoveryVerified = true;
            }
            catch { throw new AdminException("uncertain"); }
            throw new ProfileEditException("Установка или обновление остановлены. Предыдущая установка сохранена или восстановлена; обновите проверку сервера.");
        }
        finally
        {
            if (files.TryGetValue("database.json", out var database)) CryptographicOperations.ZeroMemory(database);
            if (files.TryGetValue("bot-settings.json", out var botPayload)) CryptographicOperations.ZeroMemory(botPayload);
            // Только уникальная загрузочная папка этой операции. Копия /etc/wdtt не удаляется.
            if (staging && (!dispatched || outcome != null || recoveryVerified)) try
            {
                string cleanupScript = $"set -e\n[ ! -L {DeployScripts.Quote(stage)} ] && [ -d {DeployScripts.Quote(stage)} ] && [ \"$(stat -c %u {DeployScripts.Quote(stage)})\" = \"$(id -u)\" ] && rm -rf -- {DeployScripts.Quote(stage)}\n";
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await session.RunAsync(cleanupScript, true, cleanup.Token);
                }
                catch
                {
                    // A lost upload/apply reply may leave the original channel unusable.
                    // Retry only deletion of this operation's guarded staging directory.
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await using var peer = await transport.OpenAsync(access, cleanup.Token);
                    await peer.RunAsync(cleanupScript, true, cleanup.Token);
                }
            }
            catch { }
        }
        DeployProgress.Report(progress, "complete");
        return outcome ?? throw new AdminException("uncertain");
    }
    public static bool MatchesTarget(ServerAccess access, DeployInspection inspection) => inspection.Target == Identity(access);
    private async Task ConfirmHealthAsync(ServerAccess access, bool active, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            try
            {
                if ((await admin.RunAsync(access, active ? AdminOperation.List() : AdminOperation.List().ForStoppedServer(), deadline.Token)).ServerVersion != DeployContract.ServerVersionText) throw new AdminException("uncertain");
                return;
            }
            catch (AdminException error) when (error.Code is "connection" or "server_unavailable" && !deadline.IsCancellationRequested)
            { await Task.Delay(500, deadline.Token); }
        }
    }
    public async Task RecoverAsync(ServerAccess access, bool finalize, CancellationToken token = default)
    {
        access = Detached(access);
        await using var session = await transport.OpenAsync(access, token);
        string probe = DeployScripts.Context() + "regular \"$BACKUP/attempt\" || exit 2\ncat \"$BACKUP/attempt\"\n";
        string attempt = (await session.RunAsync(probe, false, token)).Trim();
        if (!Guid.TryParseExact(attempt, "D", out _)) throw new ProfileEditException("Страховочная копия не содержит допустимый идентификатор транзакции.");
        string result = await session.RunAsync(DeployScripts.Recovery(attempt, finalize), true, token);
        if (result.Trim() != (finalize ? "WDTT_DEPLOY_FINALIZE=ok" : "WDTT_DEPLOY_ROLLBACK=ok")) throw new AdminException("uncertain");
    }
    public async Task KeepCurrentAsync(ServerAccess access, bool legacyPreparation, CancellationToken token = default)
    {
        access = Detached(access);
        await using var session = await transport.OpenAsync(access, token);
        var current = DeployInspection.Parse(await session.RunAsync(DeployScripts.Inspect(), false, token));
        if (current.Owner != "app" || current.Version != DeployContract.ServerVersionText || !current.Active ||
            (legacyPreparation ? current.Transaction != "invalid" : current.Transaction is not ("prepared" or "applying" or "rolling_back")))
            throw new ProfileEditException("Текущая установка не подтвердила готовность. Копия сохранена; выполните повторную проверку.");
        await ConfirmHealthAsync(access, true, token);
        if (legacyPreparation)
        {
            if ((await session.RunAsync(DeployScripts.ArchiveLegacyPreparation(current.Fingerprint), true, token)).Trim() != "WDTT_DEPLOY_ARCHIVE=ok")
                throw new AdminException("uncertain");
            return;
        }
        string attempt = (await session.RunAsync(DeployScripts.Context() + "regular \"$BACKUP/attempt\" || exit 2\ncat \"$BACKUP/attempt\"\n", false, token)).Trim();
        if (!Guid.TryParseExact(attempt, "D", out _)) throw new AdminException("uncertain");
        if ((await session.RunAsync(DeployScripts.KeepCurrent(attempt, current.Fingerprint), true, token)).Trim() != "WDTT_DEPLOY_KEEP=ok")
            throw new AdminException("uncertain");
        if ((await session.RunAsync(DeployScripts.Recovery(attempt, true, fingerprint: current.Fingerprint), true, token)).Trim() != "WDTT_DEPLOY_FINALIZE=ok")
            throw new AdminException("uncertain");
    }
}

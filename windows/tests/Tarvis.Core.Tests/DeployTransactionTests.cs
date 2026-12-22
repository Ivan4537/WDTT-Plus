using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class DeployTransactionTests
{
    private sealed class Host : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("wdtt-deploy-fixture-").FullName;
        public DeployPaths Paths { get; }
        public string Stage { get; }
        public string Attempt { get; } = Guid.NewGuid().ToString("D");
        public string Hash { get; }
        public Host()
        {
            Paths = new(Path.Combine(Root, "backup"), Path.Combine(Root, "config"), Path.Combine(Root, "binary"), Path.Combine(Root, "unit"), Path.Combine(Root, "lock"), Path.Combine(Root, "ownership"), Path.Combine(Root, "native-operation"));
            File.WriteAllBytes(Paths.OperationTool, DeployOperation.RuntimeBytes());
            Stage = Directory.CreateDirectory(Path.Combine(Root, "stage")).FullName;
            Directory.CreateDirectory(Paths.Config); Directory.CreateDirectory(Path.Combine(Paths.Config, "copies"));
            File.WriteAllText(Path.Combine(Paths.Config, "passwords.json"), "{\"main_password\":\"synthetic-private-owner\"}");
            File.WriteAllText(Path.Combine(Paths.Config, "wg-keys.dat"), "synthetic-key");
            File.WriteAllText(Path.Combine(Paths.Config, "outbound-profile.env"), "synthetic-outbound");
            File.WriteAllText(Path.Combine(Paths.Config, "copies", "custom.dat"), "synthetic-copy");
            File.WriteAllText(Paths.Binary, "#!/bin/sh\necho 19\n");
            File.WriteAllText(Paths.Unit, "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\ncustom-preserved-settings\n");
            File.WriteAllText(Path.Combine(Stage, "server"), $"#!/bin/sh\necho {DeployContract.ServerVersionText}\n");
            Hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Stage, "server"))));
            File.WriteAllText(Path.Combine(Root, "active"), "1"); File.WriteAllText(Path.Combine(Root, "enabled"), "1");
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(Paths.OperationTool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Path.Combine(Paths.Config, "passwords.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(Stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Paths.Binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        public string Prelude => $"ROOT={DeployScripts.Quote(Root)}\nexport WDTT_OPERATION_TOOL={DeployScripts.Quote(Paths.OperationTool)}\n" + """
                python3() { echo 'unexpected Python invocation in native deploy fixture' >&2; return 127; }
                systemctl() {
                  case "$1" in
                    is-active) [ "$(cat "$ROOT/active")" = 1 ] ;;
                    is-enabled) [ "$(cat "$ROOT/enabled")" = 1 ] ;;
                    stop) echo 0 > "$ROOT/active" ;;
                    start|restart) [ ! -e "$ROOT/start-fail" ] || return 1; if [ -f "$ROOT/config/passwords.json" ]; then cp "$ROOT/config/passwords.json" "$ROOT/started-database.json"; fi; echo 1 > "$ROOT/active" ;;
                    enable) echo 1 > "$ROOT/enabled" ;;
                    disable) echo 0 > "$ROOT/enabled" ;;
                    daemon-reload) : ;;
                    show) echo not-found ;;
                    *) return 2 ;;
                  esac
                }
                """ + "\n";
        public async Task<(int Code, string Output)> Run(string script)
        {
            var start = new ProcessStartInfo("/bin/bash") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(Prelude + script); process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            return (process.ExitCode, await output + await error);
        }
        public async Task<DeployInspection> Inspect()
        {
            var result = await Run(DeployScripts.Inspect(Paths)); Assert.Equal(0, result.Code); return DeployInspection.Parse(result.Output);
        }
        public string Install => "install -m 755 \"$STAGE/server\" \"$BINARY\"\n";
        public async Task<(int Code, string Output)> Apply(string install, string prefix = "", bool botSettings = false)
        {
            var plan = await Inspect(); return await Run(prefix + DeployScripts.Apply(Attempt, Stage, plan.Fingerprint, Hash, false, Paths, install, botSettings: botSettings));
        }
        public void BotRequest(string id, string token, bool disable = false)
        {
            string path = Path.Combine(Stage, "bot-settings.json");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new { admin_id = id, bot_token = token, disable }));
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        public void Dispose() { Directory.Delete(Root, true); }
    }

    [LinuxSshFact]
    public async Task SupervisorRecoversAbandonedWindowsTransactionWithoutClient()
    {
        using var host = new Host();
        string runtime = Path.Combine(host.Root, "operation"), recovery = Path.Combine(host.Root, "recovery.sh"), action = Path.Combine(host.Root, "action.sh");
        File.WriteAllBytes(runtime, DeployOperation.RuntimeBytes());
        File.WriteAllBytes(recovery, System.Text.Encoding.UTF8.GetBytes(host.Prelude + System.Text.Encoding.UTF8.GetString(DeployOperation.Recovery(host.Attempt, host.Paths))));
        var plan = await host.Inspect();
        File.WriteAllText(action, host.Prelude + DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, false, host.Paths, host.Install));
        if (OperatingSystem.IsLinux())
            foreach (string path in new[] { runtime, recovery, action }) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string command = $"{DeployScripts.Quote(runtime)} --test-root {DeployScripts.Quote(host.Root)} ";
        Assert.Equal(0, (await host.Run(command + $"arm {host.Attempt} {DeployScripts.Quote(recovery)}")).Code);
        Assert.Equal(0, (await host.Run(command + $"step {host.Attempt} {DeployScripts.Quote(action)}")).Code);
        string state = Path.Combine(host.Root, "var/lib/wdtt-server-installer/update-runtime", host.Attempt, "state.json");
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(state))!;
        document["heartbeat"] = 0;
        string expired = state + ".fixture-expired";
        File.WriteAllText(expired, document.ToJsonString());
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(expired, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(expired, state, true);
        // No recovery API is called: the independent guardian must do the work.
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        while (Directory.Exists(host.Paths.Backup) && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Contains("echo 19", File.ReadAllText(host.Paths.Binary));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")).Trim());
    }

    private const string BotDatabase = """
        {"main_password":"synthetic-private-owner","admin_id":"123","bot_token":"111:old_token","passwords":{"client":{"expires_at":42,"down_bytes":12345,"up_bytes":987}},"devices":{"device":"10.66.66.2"},"owner_vk_hash":"synthetic_hash","dns":"9.9.9.9","default_ports":"59980,59981,9000","unknown":{"keep":[1,2,3]}}
        """;

    [LinuxSshFact]
    public async Task ExplicitBotDisableClearsOnlyCredentialsBeforeStartAndCanRollBack()
    {
        using var host = new Host(); string path = Path.Combine(host.Paths.Config, "passwords.json");
        File.WriteAllText(path, BotDatabase); host.BotRequest("", "", disable: true);
        var result = await host.Apply(host.Install, botSettings: true); Assert.True(result.Code == 0, result.Output);
        using var actual = JsonDocument.Parse(File.ReadAllText(path)); using var old = JsonDocument.Parse(BotDatabase);
        foreach (var field in old.RootElement.EnumerateObject())
        {
            if (field.Name is "admin_id" or "bot_token") Assert.Equal("", actual.RootElement.GetProperty(field.Name).GetString());
            else Assert.True(JsonElement.DeepEquals(field.Value, actual.RootElement.GetProperty(field.Name)), field.Name);
        }
        using var started = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Root, "started-database.json")));
        Assert.Equal("", started.RootElement.GetProperty("bot_token").GetString());
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.DoesNotContain("old_token", result.Output);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(BotDatabase, File.ReadAllText(path));
    }

    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task DataOnlyRestoreKeepsClientsAndAppliesOrRetainsBot(bool blank)
    {
        using var host = new Host();
        File.Delete(host.Paths.Unit); File.Delete(host.Paths.Binary);
        File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        File.WriteAllText(Path.Combine(host.Paths.Config, "passwords.json"), BotDatabase);
        File.WriteAllText(Path.Combine(host.Paths.Config, ".android-deploy-preserved"), "Preserved by WDTT Plus Android deploy\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(host.Paths.Config, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string file in new[] { "passwords.json", "wg-keys.dat" }) File.SetUnixFileMode(Path.Combine(host.Paths.Config, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        host.BotRequest(blank ? "" : "987", blank ? "" : "222:new_token");
        Assert.Equal("preserved", (await host.Inspect()).Owner);
        string install = host.Install + "printf '# Managed by WDTT Plus Android deploy\\n# WDTT deploy compatibility: 1\\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\\n' > \"$UNIT\"\n[ \"$DTLS:$WG\" = 59980:59981 ]\n";
        var result = await host.Apply(install, botSettings: true); Assert.True(result.Code == 0, result.Output);
        using var actual = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        using var old = JsonDocument.Parse(BotDatabase);
        Assert.True(JsonElement.DeepEquals(old.RootElement.GetProperty("passwords"), actual.RootElement.GetProperty("passwords")));
        Assert.Equal(blank ? "111:old_token" : "222:new_token", actual.RootElement.GetProperty("bot_token").GetString());
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(BotDatabase, File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal("preserved", (await host.Inspect()).Owner);
    }

    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task BotUpdatePreservesAllOtherConfigurationAndSupportsFullRollback(bool blank)
    {
        using var host = new Host(); string path = Path.Combine(host.Paths.Config, "passwords.json");
        File.WriteAllText(path, BotDatabase);
        // A nested file with the same name must not escape the preservation check.
        File.WriteAllText(Path.Combine(host.Paths.Config, "copies", "passwords.json"), "nested-retained-file");
        host.BotRequest(blank ? "" : "987", blank ? "" : "222:new_token");
        var result = await host.Apply(host.Install, botSettings: true);
        Assert.True(result.Code == 0, result.Output);
        using var actual = JsonDocument.Parse(File.ReadAllText(path));
        using var original = JsonDocument.Parse(BotDatabase);
        foreach (var field in original.RootElement.EnumerateObject())
        {
            if (!blank && field.Name is "admin_id" or "bot_token") continue;
            Assert.True(JsonElement.DeepEquals(field.Value, actual.RootElement.GetProperty(field.Name)), field.Name);
        }
        Assert.Equal(blank ? "123" : "987", actual.RootElement.GetProperty("admin_id").GetString());
        Assert.Equal(blank ? "111:old_token" : "222:new_token", actual.RootElement.GetProperty("bot_token").GetString());
        if (blank) Assert.Equal(BotDatabase, File.ReadAllText(path));
        else if (OperatingSystem.IsLinux()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("synthetic-outbound", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
        Assert.Equal("nested-retained-file", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "passwords.json")));
        Assert.DoesNotContain("new_token", result.Output);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(BotDatabase, File.ReadAllText(path));
    }
    [LinuxSshTheory]
    [InlineData("partial")] [InlineData("start")] [InlineData("database")] [InlineData("nested")]
    public async Task BotFailureRestoresDatabaseAndKeysWithoutLeakingToken(string failure)
    {
        using var host = new Host(); string path = Path.Combine(host.Paths.Config, "passwords.json");
        File.WriteAllText(path, BotDatabase);
        File.WriteAllText(Path.Combine(host.Paths.Config, "copies", "passwords.json"), "original");
        host.BotRequest("987", failure == "partial" ? "" : "222:new_token");
        string install = host.Install;
        if (failure == "database") install += "printf '{}' > \"$CONFIG/passwords.json\"\n";
        if (failure == "nested") install += "printf changed > \"$CONFIG/copies/passwords.json\"\n";
        if (failure == "start") File.WriteAllText(Path.Combine(host.Root, "start-fail"), "1");
        var result = await host.Apply(install, botSettings: true);
        Assert.NotEqual(0, result.Code);
        Assert.Equal(BotDatabase, File.ReadAllText(path));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "passwords.json")));
        Assert.DoesNotContain("new_token", result.Output); Assert.DoesNotContain("old_token", result.Output);
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task FreshInstallOrReinstallAppliesBotSettingsBeforeServiceStart(bool reinstall)
    {
        using var host = new Host();
        string install = host.Install + "mkdir -p \"$CONFIG\"; printf '{\"main_password\":\"synthetic-private-owner\",\"passwords\":{},\"devices\":{}}' > \"$CONFIG/passwords.json\"\nprintf '# Managed by WDTT Plus Android deploy\\n# WDTT deploy compatibility: 1\\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\\n' > \"$UNIT\"\n";
        if (reinstall)
        {
            File.WriteAllText(Path.Combine(host.Paths.Config, "passwords.json"), BotDatabase);
            host.BotRequest("", ""); // Empty fields must retain the old bot even on reset.
        }
        else
        {
            Directory.Delete(host.Paths.Config, true); File.Delete(host.Paths.Binary); File.Delete(host.Paths.Unit);
            File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
            host.BotRequest("987", "222:new_token");
        }
        var plan = await host.Inspect();
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, !reinstall,
            host.Paths, install, reinstall: reinstall, botSettings: true));
        Assert.True(result.Code == 0, result.Output);
        using var actual = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal(reinstall ? "123" : "987", actual.RootElement.GetProperty("admin_id").GetString());
        Assert.Equal(reinstall ? "111:old_token" : "222:new_token", actual.RootElement.GetProperty("bot_token").GetString());
        using var atStart = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Root, "started-database.json")));
        Assert.Equal(reinstall ? "111:old_token" : "222:new_token", atStart.RootElement.GetProperty("bot_token").GetString());
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task HardLinkedServerBinaryHasReadableReadOnlyRefusal(bool restore)
    {
        using var host = new Host(); string link = Path.Combine(host.Root, "retained-binary");
        Assert.Equal(0, (await host.Run("ln -- " + DeployScripts.Quote(host.Paths.Binary) + " " + DeployScripts.Quote(link) + "\n")).Code);
        byte[] before = File.ReadAllBytes(host.Paths.Binary);
        var result = await host.Run(restore ? RestoreScripts.Inspect(host.Paths) : DeployScripts.Inspect(host.Paths));
        Assert.Equal(0, result.Code);
        Assert.Equal(restore ? "WDTT_RESTORE_BLOCKED=binary_links" : "WDTT_DEPLOY_BLOCKED=binary_links", result.Output.Trim());
        Assert.Equal(before, File.ReadAllBytes(host.Paths.Binary)); Assert.Equal(before, File.ReadAllBytes(link));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
        Assert.False(Directory.Exists(host.Paths.Backup));
    }
    [LinuxSshFact] public async Task PreserveUpdateAndRecoveryRestoreEntireInstallation()
    {
        using var host = new Host();
        var result = await host.Apply(host.Install); Assert.Equal(0, result.Code);
        Assert.Contains("WDTT_DEPLOY_APPLY=ok", result.Output);
        Assert.Equal("applying\n", File.ReadAllText(Path.Combine(host.Paths.Backup, "state")));
        Assert.Equal("synthetic-outbound", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
        var restore = await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths));
        Assert.Equal(0, restore.Code); Assert.Contains("WDTT_DEPLOY_ROLLBACK=ok", restore.Output);
        Assert.Equal("#!/bin/sh\necho 19\n", File.ReadAllText(host.Paths.Binary));
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "active")));
        Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Equal("synthetic-copy", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "custom.dat")));
    }
    [LinuxSshFact] public async Task ProgressReportsActualStagesWithoutChangingTheTransactionOrRetainedData()
    {
        using var host = new Host(); var before = await host.Inspect();
        byte[] database = File.ReadAllBytes(Path.Combine(host.Paths.Config, "passwords.json"));
        string unit = File.ReadAllText(host.Paths.Unit);
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, host.Install, reportProgress: true));
        Assert.Equal(0, result.Code);
        Assert.StartsWith("WDTT_DEPLOY_APPLY=ok\nWDTT_DEPLOY_UNIT_SHA256=", DeployProgressOutput.Result(result.Output).Trim());
        string[] stages = result.Output.Split('\n').Where(line => line.StartsWith("WDTT_DEPLOY_PROGRESS_V1|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["WDTT_DEPLOY_PROGRESS_V1|safety", "WDTT_DEPLOY_PROGRESS_V1|install", "WDTT_DEPLOY_PROGRESS_V1|start"], stages);
        Assert.Equal(database, File.ReadAllBytes(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal(unit, File.ReadAllText(host.Paths.Unit));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("synthetic-copy", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "custom.dat")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(before, await host.Inspect());
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task KeepVerifiedCurrentInstallationRetainsBackupAndUnblocksNextUpdate(bool corrupt)
    {
        using var host = new Host();
        Assert.Equal(0, (await host.Apply(host.Install)).Code);
        File.WriteAllText(Path.Combine(host.Root, "active"), "1");
        var current = await host.Inspect();
        byte[] database = File.ReadAllBytes(Path.Combine(host.Paths.Config, "passwords.json"));
        if (corrupt) File.AppendAllText(Path.Combine(host.Paths.Backup, "wdtt-server"), "corrupt");
        var keep = await host.Run(DeployScripts.KeepCurrent(host.Attempt, current.Fingerprint, host.Paths));
        if (corrupt)
        {
            Assert.NotEqual(0, keep.Code); Assert.True(Directory.Exists(host.Paths.Backup));
            Assert.Equal(database, File.ReadAllBytes(Path.Combine(host.Paths.Config, "passwords.json"))); return;
        }
        Assert.True(keep.Code == 0, keep.Output);
        var finalize = await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths));
        Assert.True(finalize.Code == 0, finalize.Output);
        Assert.Equal("none", (await host.Inspect()).Transaction);
        var archived = Directory.GetDirectories(host.Root, "backup.completed.*").Single();
        Assert.True(File.Exists(Path.Combine(archived, "copy", "checksums")));
        Assert.Equal(database, File.ReadAllBytes(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal(0, (await host.Apply(host.Install)).Code);
    }
    [LinuxSshFact] public async Task EmptyInstallationCanArchiveInterruptedPreparationAndDeployAgain()
    {
        using var host = new Host();
        Directory.Delete(host.Paths.Config, true); File.Delete(host.Paths.Binary); File.Delete(host.Paths.Unit);
        File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        Directory.CreateDirectory(host.Paths.Backup);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(host.Paths.Backup, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(host.Paths.Backup, "format"), "2");
        File.WriteAllText(Path.Combine(host.Paths.Backup, "state"), "preparation_failed");
        File.WriteAllText(Path.Combine(host.Paths.Backup, "attempt"), host.Attempt);
        var restore = await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths));
        Assert.True(restore.Code == 0, restore.Output);
        Assert.Equal("none", (await host.Inspect()).Transaction);
        Assert.True(Directory.GetDirectories(host.Root, "backup.incomplete.*").Length == 1);
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task LegacyPreparationIsArchivedOnlyWhenItsShapeIsKnown(bool unknown)
    {
        using var host = new Host();
        File.Copy(Path.Combine(host.Stage, "server"), host.Paths.Binary, true);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(host.Paths.Binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Path.Combine(host.Paths.Backup, "config"));
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(host.Paths.Backup, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(host.Paths.Backup, "config", "original"), "keep-this-copy");
        if (unknown) File.WriteAllText(Path.Combine(host.Paths.Backup, "state"), "unrecognized");
        var plan = await host.Inspect();
        var result = await host.Run(DeployScripts.ArchiveLegacyPreparation(plan.Fingerprint, host.Paths));
        if (unknown) { Assert.NotEqual(0, result.Code); Assert.True(Directory.Exists(host.Paths.Backup)); return; }
        Assert.True(result.Code == 0, result.Output);
        Assert.Equal("none", (await host.Inspect()).Transaction);
        string archive = Directory.GetDirectories(host.Root, "backup.incomplete.*").Single();
        Assert.Equal("keep-this-copy", File.ReadAllText(Path.Combine(archive, "copy", "config", "original")));
    }
    [LinuxSshFact] public async Task ProvenLegacyInstallUpdatesWithoutChangingItsRuntimeSettings()
    {
        using var host = new Host();
        string original = "[Service]\n# original wdtt0 startup\nExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:57120 -config-dir /etc/wdtt -wg-port 57121\n";
        File.WriteAllText(host.Paths.Unit, original);
        Assert.Equal("legacy", (await host.Inspect()).Owner);
        var root = new DirectoryInfo(Environment.CurrentDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "app/src/main/assets/deploy.sh"))) root = root.Parent;
        string source = File.ReadAllText(Path.Combine(root!.FullName, "app/src/main/assets/deploy.sh"));
        string helper = "secure_wdtt_service() {" + source.Split("secure_wdtt_service() {", 2)[1].Split("# Updating an established", 2)[0];
        string install = host.Install + "WDTT_SYSTEMD_UNIT_PATH=$UNIT\nWDTT_SERVICE_BASELINE=$BACKUP/wdtt.service\nWDTT_EXPECTED_UNIT=$STAGE/expected-unit\n" + helper + "\nsecure_wdtt_service\n";
        var applied = await host.Apply(install); Assert.True(applied.Code == 0, applied.Output);
        Assert.Equal("app", (await host.Inspect()).Owner);
        Assert.EndsWith(original.TrimEnd() + " -manage-input\n", File.ReadAllText(host.Paths.Unit));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(original, File.ReadAllText(host.Paths.Unit));
        Assert.Equal("legacy", (await host.Inspect()).Owner);
    }
    [LinuxSshFact] public async Task PreservedDataRestoresServiceAndRollsBackToDataOnlyWithoutLoss()
    {
        using var host = new Host();
        File.Delete(host.Paths.Unit); File.Delete(host.Paths.Binary);
        File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        File.WriteAllText(Path.Combine(host.Paths.Config, "passwords.json"), "{\"main_password\":\"fixture\",\"default_ports\":\"57120,57121,9100\",\"dns\":\"9.9.9.9\",\"max_passwords\":77}");
        File.WriteAllText(Path.Combine(host.Paths.Config, ".android-deploy-preserved"), "Preserved by WDTT Plus Android deploy\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(host.Paths.Config, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string file in new[] { "passwords.json", "wg-keys.dat" }) File.SetUnixFileMode(Path.Combine(host.Paths.Config, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var plan = await host.Inspect(); Assert.Equal("preserved", plan.Owner); Assert.True(plan.MayDeploy);
        string install = host.Install + "printf '# Managed by WDTT Plus Android deploy\\n# WDTT deploy compatibility: 1\\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\\n' > \"$UNIT\"\n[ \"$DTLS:$WG\" = 57120:57121 ]\n";
        Assert.Equal(0, (await host.Apply(install)).Code);
        Assert.Equal("app", (await host.Inspect()).Owner);
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "active")));
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "enabled")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal("preserved", (await host.Inspect()).Owner);
        Assert.Equal("0\n", File.ReadAllText(Path.Combine(host.Root, "active")));
        Assert.Equal("synthetic-outbound", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
    }
    [LinuxSshFact] public async Task ManualTransactionAfterInspectionBlocksAppBeforeStoppingAnything()
    {
        using var host = new Host(); var plan = await host.Inspect();
        File.WriteAllText(Path.Combine(host.Root, "transaction"), "synthetic-manual-transaction");
        Assert.Equal("standalone", (await host.Inspect()).Owner);
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, false, host.Paths, host.Install));
        Assert.NotEqual(0, result.Code); Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task FutureContractCannotBeReclassifiedAsLegacy()
    {
        using var host = new Host();
        File.WriteAllText(host.Paths.Unit, "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 2\n# wdtt0\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n");
        Assert.Equal("unknown", (await host.Inspect()).Owner);
        Assert.False((await host.Inspect()).MayDeploy);
    }
    [LinuxSshFact] public async Task LostFinalizeCanBeConfirmedOnlyFromOwnVerifiedArchive()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        var applied = await host.Inspect();
        Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, applied.Fingerprint, host.Paths))).Code);
        string finalize = DeployScripts.Recovery(host.Attempt, true, host.Paths, applied.Fingerprint);
        Assert.Equal(0, (await host.Run(finalize)).Code);
        Assert.Equal(0, (await host.Run(finalize)).Code);
        Assert.Single(Directory.GetDirectories(host.Root, "backup.completed.*"));
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(Guid.NewGuid().ToString("D"), true, host.Paths, applied.Fingerprint))).Code);
        string archive = Directory.GetDirectories(host.Root, "backup.completed.*").Single();
        File.AppendAllText(Path.Combine(archive, "copy", "config", "wg-keys.dat"), "damaged");
        Assert.NotEqual(0, (await host.Run(finalize)).Code);
    }
    [LinuxSshFact] public async Task CommittedInstallationChangePreventsFinalizeAndRollback()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        var applied = await host.Inspect(); Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, applied.Fingerprint, host.Paths))).Code);
        File.AppendAllText(host.Paths.Unit, "changed-after-commit\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, applied.Fingerprint))).Code);
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.True(Directory.Exists(host.Paths.Backup));
    }
    [LinuxSshFact] public async Task ChangedUnitOrServiceStateBlocksCommitUnderLock()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        var applied = await host.Inspect();
        File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(host.Attempt, applied.Fingerprint, host.Paths))).Code);
        Assert.Equal("applying\n", File.ReadAllText(Path.Combine(host.Paths.Backup, "state")));
        File.WriteAllText(Path.Combine(host.Root, "enabled"), "1"); File.AppendAllText(host.Paths.Unit, "changed-before-commit\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(host.Attempt, applied.Fingerprint, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
    }
    [LinuxSshFact] public async Task CommitRejectsAnotherOperationEvenWithIdenticalInstallation()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        var applied = await host.Inspect();
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(Guid.NewGuid().ToString("D"), applied.Fingerprint, host.Paths))).Code);
        Assert.Equal("applying\n", File.ReadAllText(Path.Combine(host.Paths.Backup, "state")));
    }
    [LinuxSshFact] public async Task CommitAndRepeatedFinalizationRequireVerifiedInstallationAndOwnArchive()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        var after = await host.Inspect();
        Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
        // Reply lost after rename: repeat verifies its archive, performs no new install.
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
        Assert.Single(Directory.GetDirectories(host.Root, "backup.completed.*"));
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(Guid.NewGuid().ToString("D"), true, host.Paths, after.Fingerprint))).Code);
        File.WriteAllText(Path.Combine(Directory.GetDirectories(host.Root, "backup.completed.*").Single(), "copy", "checksums"), "broken");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
    }
    [LinuxSshFact] public async Task CommitRefusesChangedUnitServiceStateOrAttemptUnderLock()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code); var after = await host.Inspect();
        string unit = File.ReadAllText(host.Paths.Unit);
        File.AppendAllText(host.Paths.Unit, "changed\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        File.WriteAllText(host.Paths.Unit, unit); File.WriteAllText(Path.Combine(host.Root, "active"), "0");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        File.WriteAllText(Path.Combine(host.Root, "active"), "1");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Commit(Guid.NewGuid().ToString("D"), after.Fingerprint, host.Paths))).Code);
        Assert.Equal("applying", (await host.Inspect()).Transaction);
    }
    [LinuxSshFact] public async Task MissingArchiveCannotProveLostFinalization()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code); var after = await host.Inspect();
        Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
        Directory.Delete(Directory.GetDirectories(host.Root, "backup.completed.*").Single(), true);
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
    }
    [LinuxSshFact] public async Task PartialReplacementRollsBackWithoutLosingKeysOrCustomFiles()
    {
        using var host = new Host();
        var result = await host.Apply(host.Install + "printf broken > \"$UNIT\"\nrm -rf \"$CONFIG/copies\"\nprintf changed > \"$CONFIG/wg-keys.dat\"\nexit 7\n");
        Assert.NotEqual(0, result.Code); Assert.Contains("WDTT_DEPLOY_ROLLBACK=ok", result.Output);
        Assert.Contains("custom-preserved-settings", File.ReadAllText(host.Paths.Unit));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.True(File.Exists(Path.Combine(host.Paths.Config, "copies", "custom.dat")));
    }
    [LinuxSshFact] public async Task SnapshotFlushFailureRestoresServiceBeforeReplacingPayload()
    {
        using var host = new Host();
        string prefix = """
            sync() {
              if [ -f "$ROOT/backup/state" ] && [ "$(cat "$ROOT/backup/state")" = prepared ]; then return 7; fi
              command sync "$@"
            }
            """ + "\n";
        var result = await host.Apply(host.Install, prefix);
        Assert.NotEqual(0, result.Code);
        Assert.Contains("echo 19", File.ReadAllText(host.Paths.Binary));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")).Trim());
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
    }
    [LinuxSshFact] public async Task InterruptedProcessLeavesVerifiedRecoverableJournal()
    {
        using var host = new Host();
        var result = await host.Apply(host.Install + "kill -KILL $$\n"); Assert.NotEqual(0, result.Code);
        Assert.Equal("applying\n", File.ReadAllText(Path.Combine(host.Paths.Backup, "state")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Contains("echo 19", File.ReadAllText(host.Paths.Binary));
    }
    [LinuxSshFact] public async Task CorruptedSnapshotAndWrongAttemptCannotRestore()
    {
        using var host = new Host(); Assert.Equal(0, (await host.Apply(host.Install)).Code);
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(Guid.NewGuid().ToString("D"), false, host.Paths))).Code);
        File.AppendAllText(Path.Combine(host.Paths.Backup, "wdtt-server"), "corrupt");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Contains("echo " + DeployContract.ServerVersionText, File.ReadAllText(host.Paths.Binary));
        Assert.Equal("invalid", (await host.Inspect()).Transaction);
    }
    [LinuxSshFact] public async Task StandaloneAndUnknownUnitRefuseMutation()
    {
        using var host = new Host();
        File.WriteAllText(host.Paths.Unit, "# Managed by WDTT Plus standalone server installer\n");
        Assert.Equal("standalone", (await host.Inspect()).Owner);
        Assert.NotEqual(0, (await host.Apply(host.Install)).Code);
        Assert.False(Directory.Exists(host.Paths.Backup));
        File.WriteAllText(host.Paths.Unit, "foreign-unit\n");
        Assert.Equal("unknown", (await host.Inspect()).Owner);
        Assert.NotEqual(0, (await host.Apply(host.Install)).Code);
    }
    [LinuxSshFact] public async Task SymlinkOrHardlinkInConfigurationRefusesBeforeStop()
    {
        using var host = new Host();
        File.CreateSymbolicLink(Path.Combine(host.Paths.Config, "unsafe"), host.Paths.Binary);
        Assert.NotEqual(0, (await host.Run(DeployScripts.Inspect(host.Paths))).Code);
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task ChangedPlanAndBadBinaryRefuseBeforeCreatingBackup()
    {
        using var host = new Host(); var plan = await host.Inspect();
        File.AppendAllText(host.Paths.Unit, "new-settings\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, false, host.Paths, host.Install))).Code);
        File.AppendAllText(Path.Combine(host.Stage, "server"), "tampered");
        Assert.NotEqual(0, (await host.Apply(host.Install)).Code);
        Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task IncompletePreparationRestartsOldServiceWithoutPartialRestore()
    {
        using var host = new Host();
        var result = await host.Apply(host.Install, "cp() { command cp \"$@\"; return 9; }\n");
        Assert.NotEqual(0, result.Code); Assert.Contains("WDTT_DEPLOY_PREPARATION=incomplete", result.Output);
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "active")));
        Assert.Contains("echo 19", File.ReadAllText(host.Paths.Binary));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
    }
    [LinuxSshFact] public async Task DisabledStoppedServiceStaysStoppedAfterUpdateAndCommit()
    {
        using var host = new Host(); File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        Assert.Equal(0, (await host.Apply(host.Install)).Code);
        Assert.Equal("0\n", File.ReadAllText(Path.Combine(host.Root, "active")));
        File.WriteAllText(Path.Combine(host.Paths.Backup, "state"), "committed\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths))).Code);
        Assert.True(Directory.GetDirectories(host.Root, "backup.completed.*").Length == 1);
    }
    [Fact] public void MachineOutputNeverAcceptsAdditionalProviderTextOrMalformedFields()
    {
        Assert.Throws<AdminException>(() => DeployInspection.Parse("private provider error\nWDTT_DEPLOY_V1|app|20|none|none|1|1|none|" + new string('a', 64)));
        Assert.Throws<AdminException>(() => DeployInspection.Parse("WDTT_DEPLOY_V1|unknown|unexpected-secret|none|none|1|1|none|" + new string('a', 64)));
    }
    [Fact] public void FutureOrUnconfirmedServerVersionCannotBeDowngraded()
    {
        foreach (string version in new[] { (DeployContract.ServerVersion + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "unknown", "0" })
            Assert.False(DeployInspection.Parse($"WDTT_DEPLOY_V1|app|{version}|none|none|1|1|none|" + new string('a', 64)).MayDeploy);
        Assert.True(DeployInspection.Parse("WDTT_DEPLOY_V1|app|20|none|none|1|1|none|" + new string('a', 64)).MayDeploy);
    }
    private const string NewUnit = "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n";
    private static string ResetInstall(Host host) => host.Install + "mkdir -m 700 \"$CONFIG\"\nprintf '{\"passwords\":{},\"devices\":{}}' > \"$CONFIG/passwords.json\"\nprintf new-key > \"$CONFIG/wg-keys.dat\"\nprintf '%s' " + DeployScripts.Quote(NewUnit) + " > \"$UNIT\"\nsystemctl enable wdtt\n";
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task ReinstallChecksTheCurrentPasswordWithoutStartingAStoppedServer(bool correct)
    {
        using var host = new Host();
        File.WriteAllText(Path.Combine(host.Root, "active"), "0");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(Path.Combine(host.Paths.Config, "passwords.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var before = await host.Inspect();
        var result = await host.Run(DeployScripts.VerifyResetPassword(correct ? "synthetic-private-owner" : "wrong-password", host.Paths));
        Assert.True(result.Code == 0, result.Output);
        Assert.Equal(correct ? "WDTT_DEPLOY_PASSWORD=ok" : "WDTT_DEPLOY_PASSWORD=invalid", result.Output.Trim());
        Assert.Equal(before, await host.Inspect()); Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.DoesNotContain("synthetic-private-owner", result.Output);
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task FullReinstallCreatesNewDataOnlyAfterVerifiedCopyAndKeepsServiceChoice(bool active)
    {
        using var host = new Host();
        File.WriteAllText(Path.Combine(host.Root, "active"), active ? "1" : "0");
        File.WriteAllText(Path.Combine(host.Root, "enabled"), active ? "1" : "0");
        var before = await host.Inspect();
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, ResetInstall(host), reinstall: true));
        Assert.True(result.Code == 0, result.Output);
        Assert.Equal("new-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.False(File.Exists(Path.Combine(host.Paths.Config, "outbound-profile.env")));
        Assert.False(Directory.Exists(Path.Combine(host.Paths.Config, "copies")));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Backup, "config", "wg-keys.dat")));
        Assert.Equal("synthetic-copy", File.ReadAllText(Path.Combine(host.Paths.Backup, "config", "copies", "custom.dat")));
        var after = await host.Inspect(); Assert.Equal(active, after.Active); Assert.Equal(active, after.Enabled);
        Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
        string archive = Assert.Single(Directory.GetDirectories(host.Root, "backup.completed.*"));
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(archive, "copy", "config", "wg-keys.dat")));
        Assert.Equal("none", (await host.Inspect()).Transaction);
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task FailedFullReinstallRestoresAllOriginalDataUnitAndService(bool active)
    {
        using var host = new Host();
        File.WriteAllText(Path.Combine(host.Root, "active"), active ? "1" : "0");
        File.WriteAllText(Path.Combine(host.Root, "enabled"), active ? "1" : "0");
        var before = await host.Inspect();
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, ResetInstall(host) + "exit 7\n", reinstall: true));
        Assert.NotEqual(0, result.Code); Assert.Contains("WDTT_DEPLOY_ROLLBACK=ok", result.Output);
        Assert.Equal(before, await host.Inspect());
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("synthetic-copy", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "custom.dat")));
        Assert.Equal("synthetic-outbound", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task ReinstallChecksNewPortsAndForeignRoutesAfterStoppingBeforeDeletingData(bool foreignRoute)
    {
        using var host = new Host(); var before = await host.Inspect();
        string network = "ss() { [ \"$(cat \"$ROOT/active\")\" = 0 ] || return 9; }\niptables() { return 1; }\nip() { " +
            "[ \"$1\" != link ] || return 1; " + (foreignRoute ? "echo '10.66.66.0/24 dev foreign-vpn';" : ":;") + " }\n";
        // Only enable network preflight; all managed filesystem paths stay temporary.
        string script = DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, ResetInstall(host), reinstall: true).Replace("[ \"$PRODUCTION\" = 1 ] || return 0", ":", StringComparison.Ordinal);
        var result = await host.Run(network + script);
        if (foreignRoute)
        {
            Assert.NotEqual(0, result.Code); Assert.Equal(before, await host.Inspect());
            Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        }
        else
        {
            Assert.True(result.Code == 0, result.Output);
            Assert.Equal("new-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        }
    }
    [LinuxSshFact] public async Task FullReinstallCopyFailureNeverDeletesCurrentDatabase()
    {
        using var host = new Host(); var before = await host.Inspect();
        var result = await host.Run("cp() { return 7; }\n" + DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, ResetInstall(host), reinstall: true));
        Assert.NotEqual(0, result.Code);
        Assert.Equal("synthetic-key", File.ReadAllText(Path.Combine(host.Paths.Config, "wg-keys.dat")));
        Assert.Equal("synthetic-copy", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "custom.dat")));
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshTheory] [InlineData("legacy")] [InlineData("unknown")] [InlineData("standalone")]
    public async Task FullReinstallRefusesUnprovenOwnerBeforeStopping(string owner)
    {
        using var host = new Host();
        File.WriteAllText(host.Paths.Unit, owner switch {
            "legacy" => "# wdtt0\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n",
            "standalone" => "# Managed by WDTT Plus standalone server installer\n", _ => "unproven\n" });
        var before = await host.Inspect(); Assert.Equal(owner, before.Owner);
        var result = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, before.Fingerprint, host.Hash, false,
            host.Paths, ResetInstall(host), reinstall: true));
        Assert.NotEqual(0, result.Code); Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshTheory] [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task BothRecoveryClientsDeleteOnlyThisReinstallationsNewInputRules(bool android, bool sameAttempt)
    {
        using var host = new Host(); Directory.CreateDirectory(host.Paths.Backup);
        File.WriteAllText(Path.Combine(host.Paths.Backup, "had_service"), "");
        File.WriteAllText(Path.Combine(host.Paths.Backup, "attempt"), host.Attempt);
        string marker = sameAttempt ? host.Attempt : Guid.NewGuid().ToString("D");
        File.WriteAllText(host.Paths.Unit, NewUnit + "# WDTT Windows replacement installation: " + marker + "\n" +
            "# WDTT Windows fresh INPUT rule: udp 56000 absent\n# WDTT Windows fresh INPUT rule: udp 56001 present\n# WDTT Windows fresh INPUT rule: tcp 22 absent\n");
        string helper = "";
        if (android)
        {
            var root = new DirectoryInfo(Environment.CurrentDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "app/src/main/java"))) root = root.Parent;
            string source = File.ReadAllText(Path.Combine(root!.FullName, "app/src/main/java/com/wdtt/plus/ui/ServerUpdateSafety.kt"));
            helper = "wdtt_rollback_new_input() {" + source.Split("wdtt_rollback_new_input() {", 2)[1].Split("    wdtt_private_backup() {", 2)[0];
            helper = helper.Replace("${'$'}", "$", StringComparison.Ordinal);
            helper = "wdtt_regular() { regular \"$@\"; }\n" + helper;
        }
        var result = await host.Run("iptables() { if [ \"$3\" = -C ]; then return 0; fi; echo \"$6 $8\" >> \"$ROOT/deleted\"; }\n" +
            DeployScripts.Context(host.Paths) + helper + (android ? "wdtt_rollback_new_input\n" : "rollback_fresh_input\n"));
        Assert.True(result.Code == 0, result.Output);
        if (sameAttempt) Assert.Equal(new[] { "udp 56000" }, File.ReadAllLines(Path.Combine(host.Root, "deleted")));
        else Assert.False(File.Exists(Path.Combine(host.Root, "deleted")));
    }
    [LinuxSshFact] public async Task FreshInstallationAndRollbackRemoveOnlyNewInstallationAndAutostart()
    {
        using var host = new Host(); Directory.Delete(host.Paths.Config, true); File.Delete(host.Paths.Binary); File.Delete(host.Paths.Unit);
        File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        var plan = await host.Inspect(); Assert.Equal("empty", plan.Owner);
        string install = host.Install + "mkdir -m 700 \"$CONFIG\"\nprintf '{}' > \"$CONFIG/passwords.json\"\nprintf 'fixture-key' > \"$CONFIG/wg-keys.dat\"\nprintf '# Managed by WDTT Plus Android deploy\\n# WDTT deploy compatibility: 1\\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\\n' > \"$UNIT\"\n";
        Assert.Equal(0, (await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, true, host.Paths, install))).Code);
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "enabled")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.False(File.Exists(host.Paths.Binary)); Assert.False(File.Exists(host.Paths.Unit)); Assert.False(Directory.Exists(host.Paths.Config));
        Assert.Equal("0\n", File.ReadAllText(Path.Combine(host.Root, "enabled"))); Assert.Equal("0\n", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task FreshRollbackDeletesOnlyNewInputRulesAndIsRepeatable()
    {
        using var host = new Host();
        Directory.Delete(host.Paths.Config, true); File.Delete(host.Paths.Binary); File.Delete(host.Paths.Unit);
        File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        var plan = await host.Inspect();
        string rules = "# WDTT Windows fresh INPUT rule: udp 56000 absent\n# WDTT Windows fresh INPUT rule: udp 56001 present\n# WDTT Windows fresh INPUT rule: tcp 22 absent\n";
        string install = host.Install + "mkdir -m 700 \"$CONFIG\"\nprintf '{}' > \"$CONFIG/passwords.json\"\nprintf '%s' " +
            DeployScripts.Quote("# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n" + rules) + " > \"$UNIT\"\nprintf fixture-key > \"$CONFIG/wg-keys.dat\"\n";
        Assert.Equal(0, (await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, true, host.Paths, install))).Code);
        string mock = """
            iptables() {
              if [ "$3" = -C ]; then [ ! -f "$ROOT/deleted-$8" ]; return; fi
              [ "$3" = -D ] || return 2
              if [ "$8" = 56000 ] && [ ! -e "$ROOT/one-failure" ]; then touch "$ROOT/one-failure"; return 1; fi
              echo "$6 $8" >> "$ROOT/deleted"
              touch "$ROOT/deleted-$8"
            }
            """ + "\n";
        Assert.NotEqual(0, (await host.Run(mock + DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal("rolling_back", (await host.Inspect()).Transaction);
        Assert.Equal(0, (await host.Run(mock + DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(new[] { "udp 56000" }, File.ReadAllLines(Path.Combine(host.Root, "deleted")));
        Assert.False(File.Exists(Path.Combine(host.Root, "deleted-56001")));
    }
    [LinuxSshFact] public async Task MalformedFreshRuleMetadataRefusesDeletionAndKeepsRecoveryCopy()
    {
        using var host = new Host();
        string script = DeployScripts.Context(host.Paths) + "rollback_fresh_input\n";
        Directory.CreateDirectory(host.Paths.Backup);
        File.WriteAllText(host.Paths.Unit, "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n" +
            "# WDTT Windows fresh INPUT rule: udp 56000 absent\n# WDTT Windows fresh INPUT rule: tcp $(touch unsafe) absent\n");
        string mock = "iptables() { touch \"$ROOT/deleted\"; }\n";
        Assert.NotEqual(0, (await host.Run(mock + script)).Code);
        Assert.False(File.Exists(Path.Combine(host.Root, "deleted")));
        Assert.True(Directory.Exists(host.Paths.Backup));
    }
    [LinuxSshFact] public async Task FreshRuleSnapshotDistinguishesExistingRules()
    {
        using var host = new Host();
        string mock = "iptables() { [ \"$8\" = 56001 ]; }\n";
        var result = await host.Run(mock + DeployScripts.Context(host.Paths) + "fresh_input_rules 56000 56001 22\n");
        Assert.Equal(0, result.Code);
        Assert.Equal("# WDTT Windows fresh INPUT rule: udp 56000 absent\n# WDTT Windows fresh INPUT rule: udp 56001 present\n", result.Output);
    }
    [LinuxSshFact] public async Task IptablesFailureIsNotTreatedAsAbsentRule()
    {
        using var host = new Host();
        var result = await host.Run("iptables() { return 4; }\n" + DeployScripts.Context(host.Paths) + "fresh_input_rules 56000 56001 22\n");
        Assert.NotEqual(0, result.Code); Assert.Empty(result.Output);
    }
    [LinuxSshFact] public async Task FailedRollbackKeepsVerifiedJournalForExplicitRecovery()
    {
        using var host = new Host();
        var result = await host.Apply(host.Install + "touch \"$ROOT/start-fail\"\nexit 7\n");
        Assert.NotEqual(0, result.Code); Assert.Contains("WDTT_DEPLOY_ROLLBACK=failed", result.Output);
        Assert.Equal("rolling_back", (await host.Inspect()).Transaction);
        File.Delete(Path.Combine(host.Root, "start-fail"));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Contains("echo 19", File.ReadAllText(host.Paths.Binary));
    }
    [LinuxSshFact] public async Task RecoveryRefusesInstallationTakenOverByStandalone()
    {
        using var host = new Host();
        var failed = await host.Apply(host.Install, "cp() { command cp \"$@\"; return 9; }\n"); Assert.NotEqual(0, failed.Code);
        File.WriteAllText(host.Paths.Unit, "# Managed by WDTT Plus standalone server installer\n");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.True(Directory.Exists(host.Paths.Backup));
        Assert.Contains("standalone", File.ReadAllText(host.Paths.Unit));
    }
}

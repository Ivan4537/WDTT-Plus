using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class ServerRestoreTransactionTests
{
    internal sealed class Host : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("wdtt-restore-fixture-").FullName;
        public DeployPaths Paths { get; }
        public string Stage { get; }
        public string Attempt { get; } = Guid.NewGuid().ToString("D");
        public string Hash { get; private set; }
        public Host()
        {
            Paths = new(Path.Combine(Root, "backup"), Path.Combine(Root, "config"), Path.Combine(Root, "binary"), Path.Combine(Root, "unit"), Path.Combine(Root, "lock"), Path.Combine(Root, "ownership"));
            Stage = Directory.CreateDirectory(Path.Combine(Root, "stage")).FullName;
            Directory.CreateDirectory(Paths.Config); Directory.CreateDirectory(Path.Combine(Paths.Config, "copies"));
            File.WriteAllText(Paths.Binary, "#!/bin/sh\nprintf '" + DeployContract.ServerVersionText + "\\n'\n"); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Paths.Binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(Paths.Unit, "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\ncustom-old-settings\n");
            Put("passwords.json", "{\"main_password\":\"original-owner-fixture\",\"passwords\":{},\"devices\":{},\"admin_down_bytes\":10}");
            Put("wg-keys.dat", string.Concat(Enumerable.Repeat(Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()) + "\n", 4)));
            Put("outbound-profile.env", "CUSTOM_MODE=original\n"); Put("backup-policy.json", "{\"enabled\":false,\"interval_hours\":48,\"retention_count\":3}");
            File.WriteAllText(Path.Combine(Paths.Config, "copies", "old-copy.dat"), "original-copy-fixture");
            File.WriteAllText(Path.Combine(Root, "active"), "1"); File.WriteAllText(Path.Combine(Root, "enabled"), "1");
            var snapshot = AdminReply.Parse(AdminMaintenanceTests.ExportResponse(AdminMaintenanceTests.Snapshot()),
                AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), "owner").Snapshot!;
            byte[] payload = snapshot.RestorePayload(); Hash = Convert.ToHexStringLower(SHA256.HashData(payload));
            File.WriteAllBytes(Path.Combine(Stage, "payload.json"), payload); Restrict();
        }
        public void Restrict()
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(Stage, "payload.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        public void Put(string name, string content)
        { string path = Path.Combine(Paths.Config, name); File.WriteAllText(path, content); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        public void ChangePayload(Action<JsonObject> change)
        {
            string path = Path.Combine(Stage, "payload.json"); var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject(); change(json);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(json); File.WriteAllBytes(path, bytes); Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)); Restrict();
        }
        public async Task<(int Code, string Output)> Run(string script, string prefix = "")
        {
            string setup = $"ROOT={DeployScripts.Quote(Root)}\n" + """
                systemctl() {
                  case "$1" in
                    is-active) [ "$(cat "$ROOT/active")" = 1 ] ;;
                    is-enabled) [ "$(cat "$ROOT/enabled")" = 1 ] ;;
                    stop) echo 0 > "$ROOT/active" ;;
                    start)
                      if [ -e "$ROOT/fail-once" ]; then rm "$ROOT/fail-once"; return 1; fi
                      [ ! -e "$ROOT/fail-always" ] || return 1; echo 1 > "$ROOT/active" ;;
                    enable) echo 1 > "$ROOT/enabled" ;;
                    disable) echo 0 > "$ROOT/enabled" ;;
                    daemon-reload) : ;;
                    show)
                      if [ "$2" = -p ] && [ "$3" = ActiveState ]; then
                        if [ "$(cat "$ROOT/active")" = 1 ]; then echo active; else echo inactive; fi
                      else echo not-found; fi ;;
                    *) return 2 ;;
                  esac
                }
                """ + "\n";
            using var process = Process.Start(new ProcessStartInfo("/bin/bash") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(setup + prefix + script); process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); return (process.ExitCode, await output + await error);
        }
        public async Task<(DeployInspection Installation, string Configuration)> Inspect()
        {
            var result = await Run(RestoreScripts.Inspect(Paths)); Assert.Equal(0, result.Code);
            string[] lines = result.Output.Trim().Split('\n'); Assert.Equal(2, lines.Length);
            return (DeployInspection.Parse(lines[0]), lines[1][16..]);
        }
        public async Task<(int Code, string Output)> Apply(string? failure = null, string prefix = "")
        {
            var plan = await Inspect(); return await Run(RestoreScripts.Apply(Attempt, Stage, plan.Installation.Fingerprint, plan.Configuration, Hash, Paths, failure), prefix);
        }
        public void Dispose() { Directory.Delete(Root, true); }
    }
    [LinuxSshFact] public async Task SuccessfulRestoreKeepsBinaryUnitOptionalFilesAndOldCopies()
    {
        using var host = new Host(); var before = await host.Inspect();
        var result = await host.Apply(); Assert.Equal(0, result.Code); Assert.Contains("WDTT_RESTORE_APPLY=ok", result.Output);
        Assert.Contains("synthetic-owner-value", File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal("CUSTOM_MODE=original\n", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
        Assert.Equal("original-copy-fixture", File.ReadAllText(Path.Combine(host.Paths.Config, "copies", "old-copy.dat")));
        var after = await host.Inspect(); Assert.Equal(before.Installation.BinaryHash, after.Installation.BinaryHash); Assert.Equal(before.Installation.UnitHash, after.Installation.UnitHash);
        Assert.Equal("applying", after.Installation.Transaction);
        Assert.Equal(0, (await host.Run(RestoreScripts.Commit(host.Attempt, after.Installation.BinaryHash, after.Installation.UnitHash, after.Configuration, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths))).Code);
        Assert.False(Directory.Exists(host.Paths.Backup)); Assert.Single(Directory.GetDirectories(host.Root, "backup.completed.*"));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(host.Paths.Config, "passwords.json")));
    }
    [LinuxSshTheory] [InlineData(false)] [InlineData(true)]
    public async Task OfflineReadUsesProtectedStdinAndExistingGoReadCommand(bool export)
    {
        using var host = new Host(); File.WriteAllText(Path.Combine(host.Root, "active"), "0");
        // A credential beyond Go's old --main-password-stdin byte limit still
        // stays on protected SSH stdin and is checked before the Go read.
        string password = new('я', 400); host.Put("passwords.json", JsonSerializer.Serialize(new { main_password = password, passwords = new { }, devices = new { } }));
        string recorded = Path.Combine(host.Root, "argv");
        File.WriteAllText(host.Paths.Binary, "#!/usr/bin/python3\nimport json,sys\nif sys.argv[1:]==['--version']: print('" + DeployContract.ServerVersionText + "'); sys.exit(0)\nopen(" + JsonSerializer.Serialize(recorded) + ", 'w').write(json.dumps(sys.argv[1:]))\nprint('{\"ok\":true}')\n");
        var operation = (export ? AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id) : AdminOperation.List()).ForStoppedServer();
        var result = await host.Run(RestoreScripts.ReadStopped(operation, password, host.Paths));
        Assert.Equal(0, result.Code); Assert.Equal("{\"ok\":true}", result.Output.Trim());
        string[] arguments = JsonSerializer.Deserialize<string[]>(File.ReadAllText(recorded))!;
        Assert.Equal(new[] { "admin", "--config-dir", host.Paths.Config, "--offline" }.Concat(operation.Arguments), arguments);
        Assert.DoesNotContain(password, File.ReadAllText(recorded)); Assert.DoesNotContain(password, result.Output);
    }
    [LinuxSshTheory] [InlineData("active")] [InlineData("wrong_password")] [InlineData("mode")]
    [InlineData("owner")] [InlineData("pending")]
    public async Task OfflineReadRefusesUnsafeOrChangedServerBeforeExecutingGo(string fault)
    {
        using var host = new Host(); File.WriteAllText(Path.Combine(host.Root, "active"), fault == "active" ? "1" : "0");
        string password = fault == "wrong_password" ? "wrong-owner" : "original-owner-fixture";
        if (fault == "mode" && !OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(host.Paths.Config, "passwords.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        if (fault == "owner") File.WriteAllText(host.Paths.Unit, "foreign unit\n");
        if (fault == "pending") { Directory.CreateDirectory(host.Paths.Backup); File.WriteAllText(Path.Combine(host.Paths.Backup, "state"), "invalid"); }
        string recorded = Path.Combine(host.Root, "called");
        File.WriteAllText(host.Paths.Binary, "#!/bin/sh\nif [ \"$1\" = --version ]; then echo " + DeployContract.ServerVersionText + "; else touch " + DeployScripts.Quote(recorded) + "; echo '{}'; fi\n");
        var result = await host.Run(RestoreScripts.ReadStopped(AdminOperation.List().ForStoppedServer(), password, host.Paths));
        Assert.False(File.Exists(recorded));
        if (fault == "wrong_password") { Assert.Equal(0, result.Code); Assert.Equal("{\"ok\":false}", result.Output.Trim()); }
        else Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(password, result.Output);
    }
    [LinuxSshFact] public async Task FailureAfterReplacementRestoresEntirePreviousInstallation()
    {
        using var host = new Host(); var before = await host.Inspect();
        var result = await host.Apply("printf broken > \"$CONFIG/outbound-profile.env\"\nexit 7\n");
        Assert.NotEqual(0, result.Code); Assert.Contains("WDTT_DEPLOY_ROLLBACK=ok", result.Output);
        Assert.Equal(before, await host.Inspect());
        Assert.Contains("original-owner-fixture", File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal("CUSTOM_MODE=original\n", File.ReadAllText(Path.Combine(host.Paths.Config, "outbound-profile.env")));
    }
    [LinuxSshFact] public async Task GoRejectedStagedDatabaseNeverStopsOrChangesCurrentServer()
    {
        using var host = new Host(); var before = await host.Inspect();
        File.WriteAllText(host.Paths.Binary, "#!/bin/sh\nif [ \"$1\" = --version ]; then echo " + DeployContract.ServerVersionText + "; else exit 1; fi\n");
        var result = await host.Apply(); Assert.NotEqual(0, result.Code);
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active"))); Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Contains("original-owner-fixture", File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
    }
    [LinuxSshFact] public async Task StartupFailureRollsBackAndRestartsOldService()
    {
        using var host = new Host(); File.WriteAllText(Path.Combine(host.Root, "fail-once"), "fixture"); var before = await host.Inspect();
        Assert.NotEqual(0, (await host.Apply()).Code); Assert.Equal(before, await host.Inspect());
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task KilledProcessLeavesVerifiedJournalForExistingDeployRecovery()
    {
        using var host = new Host(); var before = await host.Inspect();
        Assert.NotEqual(0, (await host.Apply("kill -KILL $$\n")).Code);
        Assert.Equal("applying", (await host.Inspect()).Installation.Transaction);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal(before, await host.Inspect());
    }
    [LinuxSshFact] public async Task IncompleteSafetyCopyNeverRestoresPartialData()
    {
        using var host = new Host(); var before = await host.Inspect();
        Assert.NotEqual(0, (await host.Apply(prefix: "cp() { command cp \"$@\"; return 9; }\n")).Code);
        Assert.Equal("preparation_incomplete", (await host.Inspect()).Installation.Transaction);
        Assert.Contains("original-owner-fixture", File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code); Assert.Equal(before, await host.Inspect());
    }
    [LinuxSshFact] public async Task StoppedDisabledServiceRemainsStoppedDisabledAfterCommit()
    {
        using var host = new Host(); File.WriteAllText(Path.Combine(host.Root, "active"), "0"); File.WriteAllText(Path.Combine(host.Root, "enabled"), "0");
        Assert.Equal(0, (await host.Apply()).Code); var after = await host.Inspect(); Assert.False(after.Installation.Active); Assert.False(after.Installation.Enabled);
        Assert.Equal(0, (await host.Run(RestoreScripts.Commit(host.Attempt, after.Installation.BinaryHash, after.Installation.UnitHash, after.Configuration, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths))).Code);
    }
    [LinuxSshFact] public async Task ChangedSettingsRejectStalePlanBeforeStoppingService()
    {
        using var host = new Host(); var before = await host.Inspect();
        host.Put("backup-policy.json", "{\"enabled\":true,\"interval_hours\":24,\"retention_count\":14}");
        Assert.NotEqual(0, (await host.Run(RestoreScripts.Apply(host.Attempt, host.Stage, before.Installation.Fingerprint, before.Configuration, host.Hash, host.Paths))).Code);
        Assert.False(Directory.Exists(host.Paths.Backup)); Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task TrafficCountersCanChangeWithoutInvalidatingConfigurationPlan()
    {
        using var host = new Host(); var before = await host.Inspect();
        host.Put("passwords.json", "{\"devices\":{},\"passwords\":{},\"main_password\":\"original-owner-fixture\",\"admin_down_bytes\":1000}");
        Assert.Equal(before.Configuration, (await host.Inspect()).Configuration);
        Assert.Equal(0, (await host.Run(RestoreScripts.Apply(host.Attempt, host.Stage, before.Installation.Fingerprint, before.Configuration, host.Hash, host.Paths))).Code);
    }
    [LinuxSshFact] public async Task InvalidPayloadChecksumRefusesBeforeSafetyCopy()
    {
        using var host = new Host(); host.ChangePayload(json => json["passwords.json"]!["sha256"] = new string('0', 64));
        Assert.NotEqual(0, (await host.Apply()).Code); Assert.False(Directory.Exists(host.Paths.Backup));
        Assert.Equal("1", File.ReadAllText(Path.Combine(host.Root, "active")));
    }
    [LinuxSshFact] public async Task ClientNamesThatMatchTelemetryFieldsRemainPartOfFingerprint()
    {
        using var host = new Host(); var before = await host.Inspect();
        host.Put("passwords.json", "{\"main_password\":\"original-owner-fixture\",\"passwords\":{\"traffic\":{}},\"devices\":{}}");
        Assert.NotEqual(before.Configuration, (await host.Inspect()).Configuration);
    }
    [LinuxSshFact] public async Task PayloadCannotSupplyPathsOrExecutableFiles()
    {
        using var host = new Host(); host.ChangePayload(json => json["../outside"] = json["passwords.json"]!.DeepClone());
        Assert.NotEqual(0, (await host.Apply()).Code); Assert.False(Directory.Exists(host.Paths.Backup)); Assert.False(File.Exists(Path.Combine(host.Root, "outside")));
    }
    [LinuxSshFact] public async Task ExistingConfigurationSymlinkCannotBeFollowed()
    {
        using var host = new Host(); File.CreateSymbolicLink(Path.Combine(host.Paths.Config, "foreign-link"), host.Paths.Binary);
        Assert.NotEqual(0, (await host.Run(RestoreScripts.Inspect(host.Paths))).Code); Assert.False(Directory.Exists(host.Paths.Backup));
    }
    [LinuxSshFact] public async Task PartialApplyAndDamagedSafetyManifestRefuseAutomaticRecovery()
    {
        using var host = new Host(); Assert.NotEqual(0, (await host.Apply("kill -KILL $$\n")).Code);
        File.AppendAllText(Path.Combine(host.Paths.Backup, "config", "passwords.json"), "bad");
        Assert.NotEqual(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Contains("synthetic-owner-value", File.ReadAllText(Path.Combine(host.Paths.Config, "passwords.json")));
    }
    [LinuxSshFact] public async Task StandaloneUnitAndWrongServerVersionAreNotAdopted()
    {
        using var host = new Host(); var before = await host.Inspect();
        File.WriteAllText(host.Paths.Unit, "# Managed by WDTT Plus standalone server installer\n");
        Assert.NotEqual(0, (await host.Run(RestoreScripts.Apply(host.Attempt, host.Stage, before.Installation.Fingerprint, before.Configuration, host.Hash, host.Paths))).Code);
        Assert.False(Directory.Exists(host.Paths.Backup));
    }
}

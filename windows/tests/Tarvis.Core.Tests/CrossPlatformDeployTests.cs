using System.Diagnostics;
using System.Security.Cryptography;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

// Execute the real standalone installer and the real Android ownership probe
// against the Windows transaction scripts. Every managed path is under /tmp.
public sealed class CrossPlatformDeployTests
{
    private sealed class Host : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("wdtt-cross-deploy-").FullName;
        public string Repository { get; }
        public DeployPaths Paths { get; }
        public string Stage { get; }
        public string Attempt { get; } = Guid.NewGuid().ToString("D");
        public string Hash { get; }
        public Host()
        {
            var repository = new DirectoryInfo(Environment.CurrentDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "server-installer/install.sh"))) repository = repository.Parent;
            Repository = repository?.FullName ?? throw new InvalidOperationException("Repository not found");
            Paths = new(Root + "/var/tmp/wdtt-plus-update-backup", Root + "/etc/wdtt", Root + "/usr/local/bin/wdtt-server",
                Root + "/etc/systemd/system/wdtt.service", Root + "/run/lock/wdtt-plus-update.lock", Root + "/var/lib/wdtt-server-installer/ownership");
            Directory.CreateDirectory(Root + "/var/tmp");
            Stage = Directory.CreateDirectory(Root + "/stage").FullName;
            File.WriteAllText(Stage + "/server", "#!/bin/sh\nif [ \"$1\" = --version ]; then echo " + DeployContract.ServerVersionText + "; fi\n");
            File.WriteAllText(Root + "/initial.json", "{\"main_password\":\"synthetic-owner-42\",\"admin_id\":\"\",\"bot_token\":\"\",\"passwords\":{},\"devices\":{},\"dns\":\"9.9.9.9\",\"default_ports\":\"57220,57221,9100\",\"max_passwords\":77}");
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(Stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Stage + "/server", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Root + "/initial.json", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            Hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Stage + "/server")));
        }
        public async Task<(int Code, string Output)> Run(string script)
        {
            string prelude = "QA_ROOT=" + DeployScripts.Quote(Root) + "\n" + """
                systemctl() {
                  local state="$QA_ROOT/var/lib/wdtt-server-installer"
                  case "$1" in
                    is-active) [ -f "$state/.test-service-active" ] ;;
                    is-enabled) [ -f "$state/.test-service-enabled" ] ;;
                    stop) rm -f "$state/.test-service-active" ;;
                    start|restart) touch "$state/.test-service-active" ;;
                    enable) touch "$state/.test-service-enabled" ;;
                    disable) rm -f "$state/.test-service-enabled" ;;
                    daemon-reload) : ;;
                    *) return 2 ;;
                  esac
                }
                """ + "\n";
            using var process = Process.Start(new ProcessStartInfo("bash") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(prelude + script); process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
            return (process.ExitCode, await output + await error);
        }
        public Task<(int Code, string Output)> Manual(string command) => Run(
            "WDTT_INSTALLER_TEST_MODE=1 WDTT_INSTALLER_TEST_ROOT=" + DeployScripts.Quote(Root) + " bash " +
            DeployScripts.Quote(Repository + "/server-installer/install.sh") + " " + command + "\n");
        public async Task<DeployInspection> Inspect()
        {
            var result = await Run(DeployScripts.Inspect(Paths)); Assert.Equal(0, result.Code); return DeployInspection.Parse(result.Output);
        }
        public async Task<string> AndroidProbe()
        {
            string source = File.ReadAllText(Repository + "/app/src/main/java/com/wdtt/plus/ui/DeployTab.kt");
            string function = source.Split("internal fun standaloneInstallerOwnershipProbeScript", 2)[1].Split("internal fun deploymentOwnershipFromProbe", 2)[0];
            string script = function.Split("\"\"\"", 2)[1].Split("\"\"\".trimIndent()", 2)[0]
                .Replace("${'$'}", "$", StringComparison.Ordinal).Replace("${shellQuote(normalizedPrefix)}", DeployScripts.Quote(Root), StringComparison.Ordinal);
            string helperSource = File.ReadAllText(Repository + "/app/src/main/java/com/wdtt/plus/ui/ServerInstallationProbe.kt");
            string helper = helperSource.Split("\"\"\"", 3)[1].Replace("${'$'}", "$", StringComparison.Ordinal);
            var result = await Run(helper + "\n" + script); Assert.Equal(0, result.Code); return result.Output;
        }
        public async Task Install()
        {
            var result = await Manual("install --binary " + DeployScripts.Quote(Stage + "/server") + " --config " + DeployScripts.Quote(Root + "/initial.json") + " --dtls-port 57220 --wg-port 57221 --client-port 9100 --dns 9.9.9.9 --max-passwords 77 --yes");
            Assert.True(result.Code == 0, result.Output);
        }
        public Task<(int Code, string Output)> ValidateCanonicalPreserve()
        {
            string canonical = File.ReadAllText(Repository + "/app/src/main/assets/deploy.sh");
            Assert.EndsWith("main \"$@\"\n", canonical);
            // Load only functions; never execute main or package/network setup.
            canonical = canonical[..^"main \"$@\"\n".Length]
                .Replace("/etc/wdtt", Paths.Config, StringComparison.Ordinal)
                .Replace("/etc/systemd/system/wdtt.service", Paths.Unit, StringComparison.Ordinal)
                .Replace("/usr/local/bin/wdtt-server", Paths.Binary, StringComparison.Ordinal)
                .Replace("/var/lib/wdtt-server-installer", Root + "/var/lib/wdtt-server-installer", StringComparison.Ordinal)
                .Replace("/var/log/wdtt-install.log", Root + "/install.log", StringComparison.Ordinal);
            return Run("export WDTT_INSTALL_MODE=preserve WDTT_PRESERVE_DATA=1\n" + canonical + "\nvalidate_deploy_data_mode\n");
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [LinuxSshFact]
    public async Task ManualHandoffWindowsUpdateAndroidDiscoveryAndManualReadoptionPreserveData()
    {
        using var host = new Host(); await host.Install();
        Assert.Equal("standalone", (await host.Inspect()).Owner);
        Assert.Equal(0, (await host.Manual("handoff-android --yes")).Code);
        Assert.Contains("WDTT_ANDROID_DEPLOY_MANAGED=1", await host.AndroidProbe());
        File.WriteAllText(host.Paths.Config + "/operator-state", "synthetic-preserved-content");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(host.Paths.Config + "/operator-state", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        byte[] database = File.ReadAllBytes(host.Paths.Config + "/passwords.json"), keys = File.ReadAllBytes(host.Paths.Config + "/wg-keys.dat");
        var plan = await host.Inspect(); Assert.Equal("app", plan.Owner); Assert.True(plan.MayDeploy);
        var applied = await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, false, host.Paths, "install -m 755 \"$STAGE/server\" \"$BINARY\"\n"));
        Assert.True(applied.Code == 0, applied.Output);
        var after = await host.Inspect();
        Assert.Equal(0, (await host.Run(DeployScripts.Commit(host.Attempt, after.Fingerprint, host.Paths))).Code);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, true, host.Paths, after.Fingerprint))).Code);
        Assert.Contains("WDTT_ANDROID_DEPLOY_MANAGED=1", await host.AndroidProbe());
        Assert.Equal(database, File.ReadAllBytes(host.Paths.Config + "/passwords.json"));
        Assert.Equal(keys, File.ReadAllBytes(host.Paths.Config + "/wg-keys.dat"));
        Assert.Equal("synthetic-preserved-content", File.ReadAllText(host.Paths.Config + "/operator-state"));
        var adopted = await host.Manual("adopt-android --binary " + DeployScripts.Quote(host.Stage + "/server") + " --yes");
        Assert.True(adopted.Code == 0, adopted.Output);
        Assert.Equal("standalone", (await host.Inspect()).Owner);
        Assert.Contains("WDTT_STANDALONE_MANAGED=1", await host.AndroidProbe());
        Assert.Equal(keys, File.ReadAllBytes(host.Paths.Config + "/wg-keys.dat"));
    }

    [LinuxSshFact]
    public async Task PendingWindowsTransactionBlocksManualTakeoverUntilWindowsRecovery()
    {
        using var host = new Host(); await host.Install();
        Assert.Equal(0, (await host.Manual("handoff-android --yes")).Code);
        var plan = await host.Inspect();
        Assert.Equal(0, (await host.Run(DeployScripts.Apply(host.Attempt, host.Stage, plan.Fingerprint, host.Hash, false, host.Paths, "install -m 755 \"$STAGE/server\" \"$BINARY\"\n"))).Code);
        var blocked = await host.Manual("adopt-android --binary " + DeployScripts.Quote(host.Stage + "/server") + " --yes");
        Assert.NotEqual(0, blocked.Code); Assert.Contains("незавершённая транзакция Android/Windows", blocked.Output);
        Assert.Equal("applying", (await host.Inspect()).Transaction);
        Assert.Equal(0, (await host.Run(DeployScripts.Recovery(host.Attempt, false, host.Paths))).Code);
        Assert.Equal("none", (await host.Inspect()).Transaction);
        Assert.Equal(0, (await host.Manual("adopt-android --binary " + DeployScripts.Quote(host.Stage + "/server") + " --yes")).Code);
    }

    [LinuxSshFact]
    public async Task LegacyDataOnlyStateIsRecognizedByAllThreePathsWithoutInventingAnOwner()
    {
        using var host = new Host();
        Directory.CreateDirectory(host.Paths.Config);
        File.Copy(host.Root + "/initial.json", host.Paths.Config + "/passwords.json");
        File.WriteAllText(host.Paths.Config + "/wg-keys.dat", "synthetic-preserved-key");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(host.Paths.Config, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string file in new[] { "passwords.json", "wg-keys.dat" }) File.SetUnixFileMode(host.Paths.Config + "/" + file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal("preserved", (await host.Inspect()).Owner);
        Assert.Contains("WDTT_ANDROID_DATA_PRESERVED=1", await host.AndroidProbe());
        var checkedState = await host.ValidateCanonicalPreserve(); Assert.True(checkedState.Code == 0, checkedState.Output);
        File.WriteAllText(host.Paths.Config + "/unknown-object", "unproven");
        Assert.Equal("unknown", (await host.Inspect()).Owner);
        Assert.Contains("WDTT_ANDROID_DATA_PRESERVED=0", await host.AndroidProbe());
        Assert.NotEqual(0, (await host.ValidateCanonicalPreserve()).Code);
    }
}

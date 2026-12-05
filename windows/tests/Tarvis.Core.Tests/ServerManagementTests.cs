using System.Diagnostics;
using System.Text;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class ServerManagementTests
{
    [LinuxSshTheory]
    [InlineData("none", 0)][InlineData("app", 75)][InlineData("manual", 75)][InlineData("held", 75)][InlineData("symlink", 75)]
    public async Task RestartRespectsEveryInstallersTransactionBeforeTouchingTheService(string mode, int expected)
    {
        string root = Directory.CreateTempSubdirectory("wdtt-management-").FullName;
        try
        {
            Directory.CreateDirectory(root + "/manual");
            var paths = new DeployPaths(root + "/app", root + "/config", root + "/binary", root + "/unit", root + "/lock", root + "/manual/ownership");
            // Merely being owned by the manual installer must not block API management.
            File.WriteAllText(paths.Ownership, "synthetic-manual-owner");
            string setup = mode switch {
                "app" => "mkdir \"$ROOT/app\"\n",
                "manual" => "touch \"$ROOT/manual/transaction\"\n",
                "held" => "touch \"$ROOT/lock\"; exec 8<\"$ROOT/lock\"; flock -n 8\n",
                "symlink" => "ln -s \"$ROOT/victim\" \"$ROOT/lock\"\n",
                _ => ""
            };
            var info = new ProcessStartInfo("bash") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync("ROOT=" + DeployScripts.Quote(root) + "\nsystemctl() { printf restarted > \"$ROOT/restarted\"; }\n" + setup + ServerManagementScripts.Restart(paths));
            process.StandardInput.Close(); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            string output = await stdout + await stderr;
            Assert.Equal(expected, process.ExitCode); Assert.Equal(expected == 0, File.Exists(root + "/restarted"));
            Assert.False(File.Exists(root + "/victim"));
            if (expected != 0) Assert.Contains("operation_in_progress", output);
        }
        finally { Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData("operation_in_progress")][InlineData("state_conflict")]
    public void ProvenRefusalIsNotReportedAsUncertainOrRetried(string code)
    {
        var bytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"code\":\"" + code + "\",\"message\":\"synthetic-private-message\"}");
        var error = Assert.Throws<AdminException>(() => AdminReply.Parse(bytes, AdminOperation.Settings("1.1.1.1", 50, "56000,56001,9000", "auto"), "owner"));
        Assert.Equal(code, error.Code); Assert.DoesNotContain("synthetic-private-message", error.ToString());
    }
    [Fact]
    public void SettingsTokenRoundTripsAndIsSentOnlyWhenAdvertised()
    {
        string revision = new('a', 64);
        var bytes = Encoding.UTF8.GetBytes("{\"ok\":true,\"server\":{\"dns\":\"1.1.1.1\",\"default_ports\":\"56000,56001,9000\",\"max_passwords\":50,\"settings_revision\":\"" + revision + "\"}}");
        var reply = AdminReply.Parse(bytes, AdminOperation.List(), "owner");
        Assert.Equal(revision, reply.Settings!.Revision);
        Assert.Contains("--expected-settings", AdminOperation.Settings("9.9.9.9", 51, reply.Settings.Ports, "auto", revision).Arguments);
        Assert.DoesNotContain("--expected-settings", AdminOperation.Settings("9.9.9.9", 51, reply.Settings.Ports, "auto").Arguments);
        Assert.Throws<ArgumentException>(() => AdminOperation.Settings("9.9.9.9", 51, reply.Settings.Ports, "auto", "invalid"));
    }
}

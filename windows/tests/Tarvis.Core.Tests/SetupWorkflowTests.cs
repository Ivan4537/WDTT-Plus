using Tarvis.Setup;

namespace Tarvis.Core.Tests;

public sealed class SetupWorkflowTests
{
    private sealed class SystemStub : ISetupOperations
    {
        internal SetupRequirements Requirements = new(true, 22631, true, new(true, false, false), new(true, true, false), "155.0.4283.45");
        internal int RuntimeExit, ApplicationExit, RuntimeCalls, ApplicationCalls, VerifyCalls;
        internal bool RuntimeAppears = true, BrokenApplication;
        internal SetupFailure? RuntimeFailure;
        internal string? LastOperation;
        public SetupRequirements Inspect() => Requirements;
        public string? ReadWebViewVersion() => Requirements.WebViewVersion;
        public Task<int> InstallWebViewAsync()
        {
            RuntimeCalls++;
            if (RuntimeFailure != null) throw RuntimeFailure;
            if (RuntimeAppears && RuntimeExit is 0 or 3010) Requirements = Requirements with { WebViewVersion = "155.0.4283.45" };
            return Task.FromResult(RuntimeExit);
        }
        public Task<int> RunApplicationInstallerAsync(string operation) { ApplicationCalls++; LastOperation = operation; return Task.FromResult(ApplicationExit); }
        public Task VerifyApplicationAsync()
        {
            VerifyCalls++;
            if (BrokenApplication) throw new SetupFailure(1603, "Проверка установленной службы не пройдена.");
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(null, false)] [InlineData("", false)] [InlineData("0.0.0.0", false)]
    [InlineData("155.0.0", false)] [InlineData("garbage", false)] [InlineData("155.0.0.0 beta", false)]
    [InlineData("108.9.9999.9", false)] [InlineData("109.0.1518.0", true)] [InlineData("155.0.4283.45", true)]
    public void Browser_version_is_complete_and_meets_baseline(string? version, bool expected) => Assert.Equal(expected, SetupWorkflow.HasWebView(version));

    [Theory]
    [InlineData("install")] [InlineData("repair")]
    public async Task Existing_browser_is_preserved(string operation)
    {
        var system = new SystemStub();
        Assert.Equal(0, await SetupWorkflow.RunAsync(operation, system, _ => { }));
        Assert.Equal(0, system.RuntimeCalls); Assert.Equal(1, system.ApplicationCalls); Assert.Equal(1, system.VerifyCalls);
        Assert.Equal(operation, system.LastOperation);
    }

    [Theory]
    [InlineData(null)] [InlineData("108.0.0.0")] [InlineData("invalid")]
    public async Task Missing_old_or_invalid_browser_is_installed_before_application(string? version)
    {
        var system = new SystemStub(); system.Requirements = system.Requirements with { WebViewVersion = version };
        var progress = new List<string>();
        Assert.Equal(0, await SetupWorkflow.RunAsync("install", system, progress.Add));
        Assert.Equal(1, system.RuntimeCalls); Assert.Equal(1, system.ApplicationCalls);
        Assert.True(progress.FindIndex(x => x.Contains("WebView2")) < progress.FindIndex(x => x.Contains("файлы")));
        Assert.Equal(0, await SetupWorkflow.RunAsync("repair", system, _ => { }));
        Assert.Equal(1, system.RuntimeCalls); // повторный запуск не устанавливает среду заново
    }

    [Theory]
    [InlineData(1602)] [InlineData(1618)] [InlineData(-2147219198)] [InlineData(1603)]
    public async Task Browser_failure_never_starts_or_retries_application_install(int code)
    {
        var system = new SystemStub { RuntimeExit = code }; system.Requirements = system.Requirements with { WebViewVersion = null };
        var error = await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }));
        Assert.Equal(code, error.ExitCode); Assert.Equal(1, system.RuntimeCalls); Assert.Equal(0, system.ApplicationCalls);
    }

    [Theory]
    [InlineData(12029)] [InlineData(12030)] [InlineData(12002)] [InlineData(1602)]
    public async Task Download_failure_or_cancellation_stops_before_msi(int code)
    {
        var system = new SystemStub { RuntimeFailure = new(code, "fixture download failure") };
        system.Requirements = system.Requirements with { WebViewVersion = null };
        var error = await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }));
        Assert.Same(system.RuntimeFailure, error); Assert.Equal(1, system.RuntimeCalls);
        Assert.Equal(0, system.ApplicationCalls); Assert.Equal(0, system.VerifyCalls);
    }

    [Fact]
    public async Task Successful_exit_without_browser_does_not_count_as_installation()
    {
        var system = new SystemStub { RuntimeAppears = false }; system.Requirements = system.Requirements with { WebViewVersion = null };
        Assert.Equal(1603, (await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }))).ExitCode);
        Assert.Equal(0, system.ApplicationCalls);
    }

    [Theory]
    [InlineData(3010, 0)] [InlineData(0, 3010)] [InlineData(3010, 3010)]
    public async Task Reboot_request_survives_both_installers(int browser, int application)
    {
        var system = new SystemStub { RuntimeExit = browser, ApplicationExit = application }; system.Requirements = system.Requirements with { WebViewVersion = null };
        Assert.Equal(3010, await SetupWorkflow.RunAsync("install", system, _ => { }));
        Assert.Equal(application == 3010 ? 0 : 1, system.VerifyCalls);
    }

    [Fact]
    public async Task Browser_reboot_before_registration_stops_before_application()
    {
        var system = new SystemStub { RuntimeExit = 3010, RuntimeAppears = false }; system.Requirements = system.Requirements with { WebViewVersion = null };
        Assert.Equal(3010, (await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }))).ExitCode);
        Assert.Equal(0, system.ApplicationCalls);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public async Task Unsupported_platform_or_services_blocks_before_mutation(int scenario)
    {
        var system = new SystemStub();
        system.Requirements = scenario switch {
            0 => system.Requirements with { Windows = false }, 1 => system.Requirements with { Build = 17762 },
            2 => system.Requirements with { X64 = false }, 3 => system.Requirements with { Installer = new(false, false, false) },
            4 => system.Requirements with { Installer = new(true, false, true) }, 5 => system.Requirements with { Filtering = new(true, false, false) },
            _ => system.Requirements with { Filtering = new(true, true, true) }
        };
        await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }));
        Assert.Equal(0, system.RuntimeCalls); Assert.Equal(0, system.ApplicationCalls);
    }

    [Fact]
    public async Task Removal_works_with_broken_requirements_and_never_removes_shared_browser()
    {
        var system = new SystemStub { Requirements = new(false, 0, false, default, default, null) };
        Assert.Equal(0, await SetupWorkflow.RunAsync("uninstall", system, _ => { }));
        Assert.Equal("uninstall", system.LastOperation); Assert.Equal(0, system.RuntimeCalls); Assert.Equal(0, system.VerifyCalls);
    }

    [Fact]
    public async Task Installed_files_with_broken_service_do_not_report_success()
    {
        var system = new SystemStub { BrokenApplication = true };
        await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("install", system, _ => { }));
        Assert.Equal(1, system.ApplicationCalls); Assert.Equal(1, system.VerifyCalls);
    }

    [Theory]
    [InlineData(1602)] [InlineData(1618)] [InlineData(1603)]
    public async Task Msi_failure_has_no_post_success_check(int exit)
    {
        var system = new SystemStub { ApplicationExit = exit };
        Assert.Equal(exit, (await Assert.ThrowsAsync<SetupFailure>(() => SetupWorkflow.RunAsync("repair", system, _ => { }))).ExitCode);
        Assert.Equal(1, system.ApplicationCalls); Assert.Equal(0, system.VerifyCalls);
    }
}

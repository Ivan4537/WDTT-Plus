using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
using Tarvis.Protocol;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.Service;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--sharing-ics") return InternetSharing.RunHelper();
        if (args.Length == 1 && args[0] == "--sharing-ics-sta")
        {
            // The console entry thread is MTA. Set the apartment before the
            // worker starts; CoInitializeEx cannot change an existing MTA.
            int result = 1;
            var worker = new Thread(() => result = InternetSharing.RunHelper(singleThreaded: true));
            worker.SetApartmentState(ApartmentState.STA); worker.Start(); worker.Join();
            return result;
        }
        if (args.Length == 2 && args[0] == "--sharing-ics-context") return IcsContextTrace.Run(args[1]);
        if (args.Length == 1 && args[0] is "--installer-policy" or "--installer-policy-rollback")
            return InstallerServicePolicy.Configure(args[0].EndsWith("rollback", StringComparison.Ordinal));
        if (args.Length == 1 && args[0] == "--sharing-cleanup")
        {
            // MSI runs this after StopServices, before removing any executable.
            // An active service may not race journal/ICS restoration.
            if (!PipeClient.IsServiceStopped()) return 1;
            try
            {
                var sharing = new VpnSharingLease(); sharing.RecoverAsync().GetAwaiter().GetResult();
                if (sharing.Snapshot is { } state) sharing.ReleaseAsync(state.LeaseId).GetAwaiter().GetResult();
                SharingGuard.CleanupEmptyAsync().GetAwaiter().GetResult();
                return 0;
            }
            catch { return 1; } // Retain the journal and filters; MSI must not delete recovery tools.
            finally { InternetSharing.DisposeHelper(); }
        }
        if (args.Length != 0) return 2;
        ServiceBase.Run(new TarvisService());
        return 0;
    }
}

internal sealed class TarvisService : ServiceBase
{
    private readonly CancellationTokenSource stopping = new();
    private readonly TransportRuntime runtime = new();
    private readonly UserRuntimePool<TransportRuntime> users = new(() => new(), value => value.UsesMachineNetwork);
    private bool allowInteractiveUsers;
    private Task? worker;
    private NetworkNotificationPump? networkNotifications;
    private SecurityIdentifier? authorized;
    private int stopStarted;
    public TarvisService()
    {
        ServiceName = "Tarvis.Service"; CanStop = true; CanShutdown = true;
        CanHandlePowerEvent = true; CanHandleSessionChangeEvent = true; AutoLog = false;
    }
    protected override void OnStart(string[] args)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tarvis");
        string sid = key?.GetValue("AuthorizedUserSid") as string ?? throw new InvalidOperationException("Service user is not configured");
        authorized = new(sid);
        if (!authorized.IsAccountSid()) throw new InvalidOperationException("Service user must be an account SID");
        allowInteractiveUsers = key?.GetValue("AllowInteractiveUsers") is int allow && allow == 1;
        string recoveryUser = key?.GetValue("RuntimeUserSid") as string ?? sid;
        try { if (!new SecurityIdentifier(recoveryUser).IsAccountSid()) recoveryUser = sid; }
        catch (ArgumentException) { recoveryUser = sid; }
        users.Add(recoveryUser, runtime);
        runtime.CleanupProxyRules();
        runtime.RecoverSharing();
        networkNotifications = new(async (sleeping, token) =>
        { foreach (var value in users.All()) await value.NetworkChangedAsync(sleeping, token); });
        NetworkChange.NetworkAddressChanged += OnNetworkChange;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailability;
        worker = RunAsync(stopping.Token);
    }
    protected override void OnStop()
    {
        if (Interlocked.Exchange(ref stopStarted, 1) != 0) return;
        NetworkChange.NetworkAddressChanged -= OnNetworkChange;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailability;
        stopping.Cancel();
        networkNotifications?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        worker?.GetAwaiter().GetResult();
        foreach (var value in users.All()) value.DisposeAsync().AsTask().GetAwaiter().GetResult();
        InternetSharing.DisposeHelper();
    }
    protected override void OnShutdown() => OnStop();
    protected override void OnSessionChange(SessionChangeDescription change)
    {
        if (change.Reason != SessionChangeReason.SessionLogoff) return;
        foreach (string user in users.EndSession(change.SessionId)) _ = StopLoggedOffUserAsync(user);
    }
    private async Task StopLoggedOffUserAsync(string user)
    {
        try
        {
            using var account = users.Enter(user, "disconnect");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await account.Runtime.DisconnectIfAsync(() => !users.HasSessions(user), deadline.Token);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException) { }
    }
    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (status == PowerBroadcastStatus.Suspend) networkNotifications?.Notify(true);
        else if (status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend) networkNotifications?.Notify(false);
        return true;
    }
    private void OnNetworkChange(object? sender, EventArgs e) => networkNotifications?.Notify();
    private void OnNetworkAvailability(object? sender, NetworkAvailabilityEventArgs e) => networkNotifications?.Notify();
    private NamedPipeServerStream CreatePipe(bool first)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new(authorized!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        if (allowInteractiveUsers)
            acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeProtocol.PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None), PipeProtocol.MaxFrameBytes, PipeProtocol.MaxFrameBytes, acl);
    }
    private async Task RunAsync(CancellationToken token)
    {
        var listeners = new List<NamedPipeServerStream>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            // Первый экземпляр резервирует имя. Затем четыре постоянных слушателя
            // позволяют отключению/опросу прервать длительную диагностику.
            for (int i = 0; i < 4; i++) listeners.Add(CreatePipe(first: i == 0));
            await Task.WhenAll(listeners.Select(async pipe =>
            {
                try { await ListenAsync(pipe, lifetime.Token); }
                catch { lifetime.Cancel(); throw; }
            }));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { ExitCode = 1; _ = Task.Run(Stop); }
        finally { foreach (var pipe in listeners) pipe.Dispose(); }
    }
    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                RpcRequest request = await PipeProtocol.ReadAsync<RpcRequest>(pipe, deadline.Token);
                string user = ClientUser(pipe);
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session > int.MaxValue) throw new UnauthorizedAccessException();
                users.RegisterSession(user, (int)session);
                var runtime = users.ForUser(user);
                runtime.SetTeamsUser(user);
                RpcResponse result;
                if (request.Id == Guid.Empty) result = new(PipeProtocol.Version, request.Id, false, "invalid_request_id");
                else if (request.Version != PipeProtocol.Version) result = new(PipeProtocol.Version, request.Id, false, "ipc_version_mismatch");
                else
                {
                    try
                    {
                        using var account = users.Enter(user, request.Operation);
                        if (request.Operation is "connect" or "connect_if_idle" or "connect_if_current" or "resume_trusted" or "check_hashes")
                        {
                            // Durable ownership of the machine-wide sharing journal
                            // must survive service restart, before any network change.
                            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tarvis", writable: true)
                                ?? throw new IOException("Missing service policy");
                            policy.SetValue("RuntimeUserSid", user, RegistryValueKind.String);
                        }
                        ProxyCheck? check = null;
                        ProxyAccessDetails? proxy = null;
                        CaptchaPrompt? prompt = null;
                        VkTurnPrompt? vkTurn = null;
                        IReadOnlyList<NetworkCandidate>? networks = null;
                        if (request.Teams != null && request.Operation != "teams_reset") throw new ArgumentException();
                        if (request.Captcha != null && request.Operation != "captcha_result") throw new ArgumentException();
                        if (request.VkTurn != null && request.Operation != "vk_turn_result") throw new ArgumentException();
                        if (request.Resume != null && request.Operation != "resume_trusted") throw new ArgumentException();
                        if (request.Sharing != null && request.Operation is not ("sharing_release" or "sharing_forget" or "sharing_retry")) throw new ArgumentException();
                        if (request.ExpectedRuntime != null && request.Operation is not ("connect_if_idle" or "connect_if_current" or "disconnect_current" or "proxy_details" or "proxy_firewall_retry" or "sharing_release" or "sharing_forget" or "sharing_retry" or "hotspot_power_prepare" or "hotspot_power_release")) throw new ArgumentException();
                        switch (request.Operation)
                        {
                            case "connect" when request.Start != null: await runtime.ConnectAsync(request.Start, deadline.Token); break;
                            case "connect_if_idle" when request.Start != null && request.ExpectedRuntime != null:
                                await runtime.ConnectIfIdleAsync(request.Start, request.ExpectedRuntime, deadline.Token); break;
                            case "connect_if_current" when request.Start != null && request.ExpectedRuntime != null:
                                await runtime.ConnectIfCurrentAsync(request.Start, request.ExpectedRuntime, deadline.Token); break;
                            case "resume_trusted" when request.Start != null && request.Resume != null: await runtime.ResumeTrustedAsync(request.Start, request.Resume, deadline.Token); break;
                            case "check_hashes" when request.Start != null: await runtime.CheckHashesAsync(request.Start, deadline.Token); break;
                            case "teams_reset" when request.Start == null && request.Teams != null: await runtime.ResetTeamsAsync(request.Teams, deadline.Token); break;
                            case "captcha" when request.Start == null && request.Captcha == null: prompt = runtime.Captcha(); break;
                            case "captcha_result" when request.Start == null && request.Captcha != null: await runtime.CompleteCaptchaAsync(request.Captcha, deadline.Token); break;
                            case "vk_turn" when request.Start == null && request.VkTurn == null: vkTurn = runtime.VkTurn(); break;
                            case "vk_turn_result" when request.Start == null && request.VkTurn != null: await runtime.CompleteVkTurnAsync(request.VkTurn, deadline.Token); break;
                            case "disconnect_current" when request.Start == null && request.ExpectedRuntime != null: await runtime.DisconnectCurrentAsync(request.ExpectedRuntime, deadline.Token); break;
                            case "disconnect" when request.Start == null: await runtime.DisconnectAsync(deadline.Token); break;
                            case "sharing_release" or "sharing_forget" when request.Start == null && request.Sharing != null && request.ExpectedRuntime != null:
                                await runtime.ReleaseSharingAsync(request.Sharing.LeaseId, request.ExpectedRuntime, request.Operation == "sharing_forget", deadline.Token); break;
                            case "sharing_retry" when request.Start == null && request.Sharing != null && request.ExpectedRuntime != null:
                                await runtime.RetrySharingAsync(request.Sharing.LeaseId, request.ExpectedRuntime, deadline.Token); break;
                            case "hotspot_power_prepare" or "hotspot_power_release" when request.Start == null && request.Sharing == null && request.ExpectedRuntime != null:
                                await runtime.HotspotPowerAsync(request.ExpectedRuntime, request.Operation == "hotspot_power_prepare", deadline.Token); break;
                            case "probe" when request.Start == null: check = await runtime.CheckProxyAsync(deadline.Token); break;
                            case "proxy_details" when request.Start == null && request.ExpectedRuntime != null:
                                proxy = await runtime.ProxyDetailsAsync(request.ExpectedRuntime, deadline.Token); break;
                            case "proxy_firewall_retry" when request.Start == null && request.ExpectedRuntime != null:
                                await runtime.RetryProxyFirewallAsync(request.ExpectedRuntime, deadline.Token); break;
                            case "status" when request.Start == null: break;
                            case "networks" when request.Start == null: networks = await runtime.NetworksAsync(deadline.Token); break;
                            default: throw new ArgumentException();
                        }
                        var snapshot = UserSnapshot(user, runtime);
                        result = new(PipeProtocol.Version, request.Id, true, snapshot.State, networks == null ? snapshot : null, check, prompt, proxy, networks, vkTurn);
                    }
                    catch (OtherWindowsUserActiveException) { result = new(PipeProtocol.Version, request.Id, false, "other_windows_user", UserSnapshot(user, runtime)); }
                    catch (RuntimeChangedException) { result = new(PipeProtocol.Version, request.Id, false, "runtime_changed", runtime.Snapshot()); }
                    catch (RemoteManagementException) { result = new(PipeProtocol.Version, request.Id, false, "remote_management_active", runtime.Snapshot()); }
                    catch (OtherVpnActiveException) { result = new(PipeProtocol.Version, request.Id, false, "other_vpn_active", runtime.Snapshot()); }
                    catch (ProxyNetworkUnavailableException) { result = new(PipeProtocol.Version, request.Id, false, "proxy_network_unavailable", runtime.Snapshot()); }
                    catch (VpnSharingException error) { result = new(PipeProtocol.Version, request.Id, false, error.Code, runtime.Snapshot()); }
                    catch (ProxyFirewallException error) { result = new(PipeProtocol.Version, request.Id, false, error.Code, runtime.Snapshot()); }
                    catch (RuntimeBusyException) { result = new(PipeProtocol.Version, request.Id, false, request.Operation == "check_hashes" ? "hash_check_busy" : "runtime_busy", runtime.Snapshot()); }
                    catch (HashCheckCooldownException) { result = new(PipeProtocol.Version, request.Id, false, "hash_check_cooldown", runtime.Snapshot()); }
                    catch (ArgumentException) { result = new(PipeProtocol.Version, request.Id, false, "invalid_request", runtime.Snapshot()); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { result = new(PipeProtocol.Version, request.Id, false, "cancelled", runtime.Snapshot()); }
                    catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.TimeoutException)
                    { result = new(PipeProtocol.Version, request.Id, false, "operation_failed", runtime.Snapshot()); }
                }
                await PipeProtocol.WriteResponseAsync(pipe, result, deadline.Token);
            }
            catch (Exception error) when (error is IOException or ArgumentException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            // Read EOF переводит канал в Broken; IsConnected уже false,
            // но Disconnect всё равно обязателен перед новым ожиданием клиента.
            finally { pipe.Disconnect(); }
        }
    }
    private ServiceSnapshot UserSnapshot(string user, TransportRuntime value)
    {
        var snapshot = value.Snapshot();
        return !value.UsesMachineNetwork && users.OtherUserBusy(user) ? snapshot with { State = "other_user_active" } : snapshot;
    }
    private string ClientUser(NamedPipeServerStream pipe)
    {
        WindowsIdentity? identity = null;
        try
        {
            // Capture the client's query-only token, then inspect it as the
            // service. Identification impersonation cannot load dependencies
            // needed by lazy token inspection on some Windows versions.
            pipe.RunAsClient(() => identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query));
            if (identity?.User == null || identity.Groups == null) throw new UnauthorizedAccessException();
            bool network = identity.Groups.Contains(new SecurityIdentifier(WellKnownSidType.NetworkSid, null));
            bool interactive = identity.Groups.Contains(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null));
            if (network || !(authorized != null && identity.User.Equals(authorized) || identity.User.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                allowInteractiveUsers && interactive && identity.User.IsAccountSid())) throw new UnauthorizedAccessException();
            return identity.User.Value;
        }
        finally { identity?.Dispose(); }
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
}

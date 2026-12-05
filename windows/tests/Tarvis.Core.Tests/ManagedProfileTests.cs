using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ManagedProfileTests : IDisposable
{
    private const string Binding = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Key = "kkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkk";
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-managed-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    { public byte[] Protect(byte[] data) => data.Select(x => (byte)(x ^ 0xab)).ToArray(); public byte[] Unprotect(byte[] data) => Protect(data); }
    private ProfileRepository Vault => new(root, new Protection());
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public override DateTimeOffset GetUtcNow() => At;
        public void Advance(int seconds = 6) => At += TimeSpan.FromSeconds(seconds);
    }
    private sealed class Gateway : IRemoteGateway
    {
        public int Receives, Checks, Begins, Completes;
        public bool? LastContinuation;
        public Action? After;
        public Exception? Error;
        public RemoteDelivery Delivery = Base();
        public RemoteAccessStatus Status = new() { AllowConnect = true, Revision = 1, ActionAvailable = true };
        public RemoteLaunch Launch = new() { Url = "https://example.org/action?state=synthetic", CompletionKey = Key, CompletionUrl = "https://wdttplus.ru/opaque/status", CompletionExpires = 1800001000 };
        public (string State, string Document) Completion = ("ready", "https://wdttplus.ru/c/abcdef");
        public Guid Device; public IReadOnlyCollection<string> Bindings = [];
        public Task<RemoteDelivery> ReceiveAsync(string link, Guid device, IReadOnlyCollection<string> bindings, CancellationToken token)
        { Receives++; Device = device; Bindings = bindings; After?.Invoke(); if (Error != null) throw Error; return Task.FromResult(Delivery); }
        public Task<RemoteAccessStatus> StatusAsync(Profile p, Guid device, CancellationToken token)
        { Checks++; After?.Invoke(); if (Error != null) throw Error; return Task.FromResult(Status); }
        public Task<RemoteLaunch> BeginAsync(Profile p, Guid device, bool continuation, CancellationToken token)
        { Begins++; LastContinuation = continuation; After?.Invoke(); if (Error != null) throw Error; return Task.FromResult(Launch); }
        public Task<(string State, string Document)> CompleteAsync(RemoteLaunch launch, Guid device, CancellationToken token)
        { Completes++; After?.Invoke(); if (Error != null) throw Error; return Task.FromResult(Completion); }
    }
    private static RemoteDelivery Base(string binding = Binding) => new() { Kind = "base", Connection = new() { Host = "vpn.example.org", Password = "connection-fixture", Name = "Тест" },
        CapabilityKey = Key, CapabilityBinding = binding, Binding = binding, CapabilityUrl = "https://wdttplus.ru/opaque/access", Revision = 1, MaxWorkers = 18 };
    private static RemoteDelivery Update(string binding = Binding, long revision = 2) => new() { Kind = "update", Binding = binding, Revision = revision,
        Connection = new() { Host = "new.example.org", Password = "new-fixture", Hashes = "synthetic_hash_1234", Name = "Обновлено" } };
    private void Populate()
    {
        var current = Vault.Load(); var candidate = ManagedProfiles.Apply(current, 0, Base());
        candidate.Profiles[0].Connection.Hashes = "synthetic_hash_1234"; Vault.Save(candidate);
    }

    [Fact]
    public void InitialImportUsesServerAllowanceAndRedeliveryKeepsTheOwnersChoice()
    {
        var store = ManagedProfiles.Apply(new(), 0, Base());
        Assert.Equal(18, store.Profiles[0].Workers);
        Assert.Equal(18, store.Profiles[0].Connection.MaxWorkers);
        store.Profiles[0].Workers = 9;
        Assert.Equal(9, ManagedProfiles.Apply(store, 0, Base()).Profiles[0].Workers);
        Assert.Equal(9, store.Profiles[0].Workers);
    }

    [Fact]
    public void LaterLimitsClampTheSavedChoiceWithoutRaisingIt()
    {
        var store = ManagedProfiles.Apply(new(), 0, Base());
        var reduced = ManagedProfiles.Apply(store, 0, new() { Kind = "update", Binding = Binding, Revision = 2,
            Connection = new() { Hashes = "synthetic_hash_1234" }, MaxWorkers = 9 });
        Assert.Equal(9, reduced.Profiles[0].Workers);
        var increased = ManagedProfiles.Apply(reduced, 0, new() { Kind = "update", Binding = Binding, Revision = 3,
            Connection = new() { Hashes = "synthetic_hash_1234" }, MaxWorkers = 27 });
        Assert.Equal(9, increased.Profiles[0].Workers);
        Assert.Equal(27, increased.Profiles[0].Connection.MaxWorkers);
    }

    [Fact]
    public void MissingAllowanceDoesNotInventAMaximum()
    {
        var delivery = new RemoteDelivery { Kind = "base", Connection = new() { Host = "vpn.example.org", Password = "fixture" },
            CapabilityKey = Key, CapabilityBinding = Binding, CapabilityUrl = "https://wdttplus.ru/opaque/access" };
        var store = ManagedProfiles.Apply(new(), 0, delivery);
        Assert.Equal(9, store.Profiles[0].Workers);
        Assert.Equal(0, store.Profiles[0].Connection.MaxWorkers);
        store = ManagedProfiles.Apply(new(), 0, Base());
        var repeated = ManagedProfiles.Apply(store, 0, delivery);
        Assert.Equal(18, repeated.Profiles[0].Workers);
        Assert.Equal(18, repeated.Profiles[0].Connection.MaxWorkers);
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(false, false, true, true, false)]
    public async Task ExplicitActionNeverFallsBackToOtherCapability(bool continuation, bool actionOffered, bool continuationOffered, bool hasCapability, bool permitted)
    {
        Populate(); var store = Vault.Load();
        if (hasCapability)
        {
            store.Profiles[0].ContinuationKey = Key; store.Profiles[0].ContinuationUrl = "https://wdttplus.ru/opaque/continue";
            store.Profiles[0].ContinuationExpires = 1800001000; Vault.Save(store);
        }
        var gateway = new Gateway { Status = new() { AllowConnect = true, Revision = 1, ActionAvailable = actionOffered,
            ContinuationAvailable = continuationOffered, ContinuationExpires = 1800001000 } };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        if (permitted)
        {
            await service.BeginAsync(0, useContinuation: continuation);
            Assert.Equal(1, gateway.Begins); Assert.Equal(continuation, gateway.LastContinuation);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ProfileEditException>(() => service.BeginAsync(0, useContinuation: continuation));
            Assert.Equal("managed_access", error.Code); Assert.Equal(0, gateway.Begins);
        }
    }

    [Fact]
    public async Task DeniedStartShowsServerReasonAndCorrectionWithoutLeakingProfileSecrets()
    {
        Populate(); string secret = Vault.Load().Profiles[0].Connection.Password;
        var gateway = new Gateway { Status = new() { AllowConnect = false, Revision = 2,
            Title = "Доступ приостановлен", Message = "Проверьте состояние профиля", Detail = secret } };
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => new ManagedProfiles(Vault, gateway, new Clock()).PrepareStartAsync(0));
        Assert.Equal("managed_access", error.Code);
        Assert.Contains("Доступ приостановлен", error.Message);
        Assert.DoesNotContain(secret, error.Message);
        Assert.Equal(0, gateway.Begins);
    }

    [Fact]
    public void BrowserOwnerSurvivesBoundRedeliveryAndUpdateButNeverReplacementOrForget()
    {
        Populate(); var store = Vault.Load(); string owner = Guid.NewGuid().ToString("D");
        store.Profiles[0].BrowserId = owner; Vault.Save(store);
        Assert.Equal(owner, ManagedProfiles.Apply(store, 0, Base()).Profiles[0].BrowserId);
        Assert.Equal(owner, ManagedProfiles.Apply(store, 0, Update()).Profiles[0].BrowserId);
        var local = new ProfileStore(); local.Profiles[0].BrowserId = owner;
        Assert.Equal("", ManagedProfiles.Apply(local, 0, Base()).Profiles[0].BrowserId);
        new ManagedProfiles(Vault, new Gateway(), new Clock()).Forget(0);
        Assert.Equal("", Vault.Load().Profiles[0].BrowserId);
    }

    [Fact]
    public async Task Activation_selects_destination_once_for_new_base()
    {
        var gateway = new Gateway(); var service = new ManagedProfiles(Vault, gateway, new Clock()); int choices = 0;
        var result = await service.ReceiveActivationAsync("https://wdttplus.ru/c/abcdef", (store, document) =>
        { choices++; Assert.Equal("base", document.Kind); Assert.False(store.Profiles[2].Managed); return Task.FromResult<int?>(2); });
        Assert.NotNull(result); Assert.Equal(2, result.Slot); Assert.True(result.WasEmpty);
        Assert.Equal(1, choices); Assert.Equal(1, gateway.Receives); Assert.Equal(2, Vault.Load().SelectedSlot);
        Assert.True(Vault.Load().Profiles[2].Managed); Assert.False(Vault.Load().Profiles[0].Managed);
        Assert.DoesNotContain(Binding, result.ToString());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Activation_return_routes_to_its_binding_instead_of_selected_profile(bool update)
    {
        Populate(); var initial = Vault.Load(); initial.SelectedSlot = 2; Vault.Save(initial);
        var gateway = new Gateway { Delivery = update ? Update() : Base() };
        var result = await new ManagedProfiles(Vault, gateway, new Clock()).ReceiveActivationAsync("https://wdttplus.ru/c/abcdef",
            (_, _) => throw new InvalidOperationException("Bound activation must not ask for another profile"));
        Assert.Equal(0, result!.Slot); Assert.Equal(0, Vault.Load().SelectedSlot);
        Assert.False(Vault.Load().Profiles[2].Managed); Assert.Equal(Binding, Vault.Load().Profiles[0].Binding);
        Assert.Equal("synthetic_hash_1234", Vault.Load().Profiles[0].Connection.Hashes);
        Assert.Equal(update ? 2 : 1, Vault.Load().Profiles[0].Revision);
        Assert.Equal(1, gateway.Receives);
    }

    [Fact]
    public async Task Unknown_update_and_cancel_never_replace_local_profiles()
    {
        Populate(); var before = JsonSerializer.Serialize(Vault.Load());
        var gateway = new Gateway { Delivery = Update(new string('z', 32)) };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        await Assert.ThrowsAsync<ProfileEditException>(() => service.ReceiveActivationAsync("https://wdttplus.ru/c/abcdef", (_, _) => Task.FromResult<int?>(2)));
        Assert.Equal(before, JsonSerializer.Serialize(Vault.Load()));
        gateway.Delivery = Base(new string('z', 32));
        Assert.Null(await service.ReceiveActivationAsync("https://wdttplus.ru/c/abcdef", (_, _) => Task.FromResult<int?>(null)));
        Assert.Equal(before, JsonSerializer.Serialize(Vault.Load()));
    }

    [Fact]
    public async Task Concurrent_edit_during_activation_selection_is_preserved()
    {
        var gateway = new Gateway(); var service = new ManagedProfiles(Vault, gateway, new Clock());
        await Assert.ThrowsAsync<ProfileEditException>(() => service.ReceiveActivationAsync("https://wdttplus.ru/c/abcdef", (_, _) =>
        { var edited = Vault.Load(); edited.Profiles[1].Name = "Сохранённая правка"; Vault.Save(edited); return Task.FromResult<int?>(0); }));
        Assert.Equal("Сохранённая правка", Vault.Load().Profiles[1].Name); Assert.False(Vault.Load().Profiles[0].Managed);
    }

    [Fact]
    public async Task Manual_hash_input_changes_only_local_values_without_network()
    {
        Populate(); var expected = Vault.Load().Profiles[0]; expected.Connection.Hashes = "new_fixture_hash";
        var gateway = new Gateway(); var service = new ManagedProfiles(Vault, gateway, new Clock());
        await service.SetLocalHashesAsync(0, "new_fixture_hash,new_fixture_hash");
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(Vault.Load().Profiles[0]));
        Assert.Equal(0, gateway.Receives + gateway.Checks + gateway.Begins + gateway.Completes);
    }

    [Theory]
    [InlineData("")] [InlineData("https://evil.example/not-a-call")]
    [InlineData("hash_fixture_1,hash_fixture_2,hash_fixture_3,hash_fixture_4,hash_fixture_5")]
    public async Task Invalid_manual_values_preserve_profile(string values)
    {
        Populate(); string before = JsonSerializer.Serialize(Vault.Load());
        await Assert.ThrowsAsync<ProfileEditException>(() => new ManagedProfiles(Vault, new Gateway()).SetLocalHashesAsync(0, values));
        Assert.Equal(before, JsonSerializer.Serialize(Vault.Load()));
    }
    [Fact]
    public async Task TrustedRestoreBypassesCachedGrantAndNeverSendsCapabilitiesToService()
    {
        Populate(); var gateway = new Gateway(); var clock = new Clock(); var managed = new ManagedProfiles(Vault, gateway, clock);
        var before = Vault.Load(); before.Profiles[0].Mode = "vpn";
        before.Profiles[0].TrustedNetworks = new() { Enabled = true, Ssids = ["Home"] }; Vault.Save(before);
        await managed.PrepareStartAsync(0); Assert.Equal(1, gateway.Checks); clock.Advance();
        var pending = new ServiceSnapshot("trusted_resume_required", 0, 1, "vpn", "Ethernet", [], InstanceId: Guid.NewGuid(), TrustedResumeTicket: Guid.NewGuid());
        RpcRequest? request = null;
        Task<RpcResponse> Rpc(RpcRequest r, CancellationToken t)
        { request = r; return Task.FromResult(new RpcResponse(PipeProtocol.Version, r.Id, true, "connecting")); }
        await TrustedNetworkResume.RestoreAsync(pending, Vault, managed, Rpc);
        Assert.Equal(2, gateway.Checks); Assert.True(request!.Start!.ManagedProfile); Assert.True(request.Start.TrustedNetworks.Enabled);
        string wire = JsonSerializer.Serialize(request, PipeProtocol.Json);
        Assert.DoesNotContain(Key, wire); Assert.DoesNotContain(Binding, wire); Assert.DoesNotContain("/opaque/access", wire);
        clock.Advance(); gateway.Status = new() { AllowConnect = false };
        request = null;
        await Assert.ThrowsAsync<ProfileEditException>(() => TrustedNetworkResume.RestoreAsync(pending, Vault, managed, Rpc));
        Assert.Null(request); Assert.Equal(3, gateway.Checks);
    }
    [Fact]
    public async Task DisconnectDuringFreshAccessCheckMakesTheLateResumeTicketUnusable()
    {
        Populate(); var lifecycle = new TrustedNetworkLifecycle(); lifecycle.Observe(false, true, true, true); lifecycle.Observe(false, true, false, true);
        var pending = new ServiceSnapshot("trusted_resume_required", 0, 1, "vpn", "Ethernet", [], InstanceId: Guid.NewGuid(), TrustedResumeTicket: lifecycle.Ticket);
        var gateway = new Gateway { After = lifecycle.Reset }; var managed = new ManagedProfiles(Vault, gateway, new Clock());
        Task<RpcResponse> Rpc(RpcRequest request, CancellationToken token)
        {
            Assert.False(lifecycle.Accept(request.Resume!.Ticket));
            return Task.FromResult(new RpcResponse(PipeProtocol.Version, request.Id, false, "runtime_busy"));
        }
        Assert.False((await TrustedNetworkResume.RestoreAsync(pending, Vault, managed, Rpc)).Ok);
        Assert.Equal(1, gateway.Checks);
    }
    [Fact]
    public async Task ReceivePersistsDeviceIdentityAndProtectsCredentialsWithoutRpc()
    {
        string device = Vault.Load().DeviceId; var gateway = new Gateway(); var service = new ManagedProfiles(Vault, gateway);
        var saved = await service.ReceiveAsync(0, "https://wdttplus.ru/c/abcdef?open=123");
        Assert.Equal(device, saved.DeviceId); Assert.Equal(Guid.Parse(device), gateway.Device);
        Assert.True(saved.Profiles[0].Managed); Assert.Equal(Binding, saved.Profiles[0].Binding); Assert.Null(saved.Profiles[0].Server);
        string file = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "profiles.dpapi")));
        Assert.DoesNotContain(Key, file); Assert.DoesNotContain("connection-fixture", file);
        Assert.Throws<ProfileEditException>(() => ProfileEdits.ExportConnection(saved, 0));
        Assert.Throws<ProfileEditException>(() => RuntimeSettings.CreateStart(saved, 0));
    }
    [Fact]
    public void DuplicateBindingAndReplacingManagedIdentityAreRejected()
    {
        var store = ManagedProfiles.Apply(new(), 0, Base());
        Assert.Throws<ProfileEditException>(() => ManagedProfiles.Apply(store, 1, Base()));
        Assert.Throws<ProfileEditException>(() => ManagedProfiles.Apply(store, 0, Base(new string('z', 32))));
        Assert.False(store.Profiles[1].Managed);
    }
    [Fact]
    public async Task PendingRevisionBlocksRpcUntilBoundUpdateApplied()
    {
        Populate(); var gateway = new Gateway { Status = new() { AllowConnect = true, Revision = 2, UpdateDocument = "https://wdttplus.ru/c/abcdef" }, Delivery = Update() };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        var calls = new List<RpcRequest>();
        var commands = new HeadlessCommands(Vault, (r,t) => { calls.Add(r); return Task.FromResult(new RpcResponse(PipeProtocol.Version,r.Id,true,"connected",null)); }, new StringReader(""), new StringWriter(), new StringWriter(), service);
        Assert.Equal(2, await commands.RunAsync(["connect", "1"])); Assert.Empty(calls);
        Assert.Equal(2, Vault.Load().Profiles[0].PendingRevision);
        await service.UpdateAsync(0); Assert.Equal(2, Vault.Load().Profiles[0].Revision);
        gateway.Status = new() { AllowConnect = true, Revision = 2 };
        Assert.Equal(0, await commands.RunAsync(["connect", "1"])); Assert.Single(calls);
        string rpc = JsonSerializer.Serialize(calls[0], PipeProtocol.Json);
        Assert.DoesNotContain(Key, rpc); Assert.DoesNotContain(Binding, rpc); Assert.DoesNotContain("/opaque/access", rpc);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(0, 1, false)]
    public async Task StatusWithoutOfferedDocumentDoesNotInventUpdateOrChangeAccessDecision(long revision, long pending, bool allow)
    {
        Populate(); var before = Vault.Load();
        before.Profiles[0].Revision = revision; before.Profiles[0].PendingRevision = pending;
        before.Profiles[0].Workers = 18; Vault.Save(before);
        var gateway = new Gateway { Status = RemoteDocuments.ParseStatus(JsonSerializer.Serialize(new
        { version = 1, allow_connect = allow, profile = new { revision = 2, update_available = false, document = "" } })) };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        if (allow) Assert.Equal(18, (await service.PrepareStartAsync(0)).Workers);
        else Assert.Equal("managed_access", (await Assert.ThrowsAsync<ProfileEditException>(() => service.PrepareStartAsync(0))).Code);
        var after = Vault.Load().Profiles[0];
        Assert.Equal(revision, after.Revision); Assert.Equal(revision, after.PendingRevision);
        Assert.Equal(allow, after.LastAllowConnect);
        Assert.Equal("synthetic_hash_1234", after.Connection.Hashes);
        Assert.False(ManagedUpdatePresentation.Create(after, gateway.Status).Required);
        Assert.DoesNotContain("ожидается", ManagedProfiles.Describe(after, gateway.Status));
        var error = await Assert.ThrowsAsync<ProfileEditException>(() => service.UpdateAsync(0));
        Assert.Contains("не предлагает новых настроек", error.Message);
        Assert.Equal(0, gateway.Receives); Assert.Equal(1, gateway.Checks);
    }

    [Fact]
    public async Task InitialProfileWithoutRevisionCanReceiveExplicitUpdateAndKeepsLocalSettings()
    {
        Populate(); var before = Vault.Load(); before.Profiles[0].Revision = 0;
        before.Profiles[0].PendingRevision = 0; before.Profiles[0].Workers = 18; Vault.Save(before);
        var gateway = new Gateway { Status = new() { AllowConnect = true, Revision = 1, UpdateDocument = "https://wdttplus.ru/c/abcdef" }, Delivery = Update(revision: 1) };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        Assert.Equal("managed_update", (await Assert.ThrowsAsync<ProfileEditException>(() => service.PrepareStartAsync(0))).Code);
        Assert.True(ManagedUpdatePresentation.Create(Vault.Load().Profiles[0], gateway.Status).Available);
        var after = (await service.UpdateAsync(0)).Profiles[0];
        Assert.Equal(1, after.Revision); Assert.Equal(1, after.PendingRevision);
        Assert.Equal(18, after.Workers); Assert.Equal(1, gateway.Receives);
    }
    [Fact]
    public void PartialConnectionUpdatePreservesHostAndPasswordButReplacesCompleteHashSet()
    {
        var store = ManagedProfiles.Apply(new(),0,Base()); store.Profiles[0].Connection.Hashes = "old_hash";
        var updated = ManagedProfiles.Apply(store,0,new() { Kind="update", Binding=Binding, Revision=2,
            Connection=new() { Host="",Password="",Hashes="new_hash",DtlsPort=57000,WgPort=57001,LocalPort=9001 } });
        Assert.Equal("vpn.example.org",updated.Profiles[0].Connection.Host);Assert.Equal("connection-fixture",updated.Profiles[0].Connection.Password);
        Assert.Equal("new_hash",updated.Profiles[0].Connection.Hashes);Assert.Equal(57000,updated.Profiles[0].Connection.DtlsPort);
        Assert.Equal("old_hash",store.Profiles[0].Connection.Hashes);
    }
    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task RejectedAndTemporaryStatusNeverStartsTransport(bool authoritative)
    {
        Populate(); var gateway=new Gateway { Error=new RemoteRequestException(authoritative) };var service=new ManagedProfiles(Vault,gateway,new Clock());
        await Assert.ThrowsAsync<RemoteRequestException>(()=>service.PrepareStartAsync(0));Assert.Equal(1,gateway.Checks);
        Assert.Equal(authoritative ? false : null,Vault.Load().Profiles[0].LastAllowConnect);
    }
    [Fact]
    public async Task CacheExpiresAndRateLimitDoesNotRepeatRequest()
    {
        Populate();var gateway=new Gateway();var clock=new Clock();var service=new ManagedProfiles(Vault,gateway,clock);
        await service.CheckAsync(0);await service.CheckAsync(0);Assert.Equal(1,gateway.Checks);
        await Assert.ThrowsAsync<ProfileEditException>(()=>service.CheckAsync(0,true));Assert.Equal(1,gateway.Checks);
        clock.Advance(31);gateway.Status=new(){AllowConnect=false};
        await Assert.ThrowsAsync<ProfileEditException>(()=>service.PrepareStartAsync(0));Assert.Equal(2,gateway.Checks);
        Assert.False(Vault.Load().Profiles[0].LastAllowConnect);
    }
    [Fact]
    public async Task ForcedDeniedReplyCannotLeaveOldGrantAfterConcurrentEdit()
    {
        Populate();var gateway=new Gateway();var clock=new Clock();var service=new ManagedProfiles(Vault,gateway,clock);
        await service.CheckAsync(0);clock.Advance();gateway.Status=new(){AllowConnect=false};
        gateway.After=()=>{var other=Vault.Load();other.Profiles[1].Name="Правка другого окна";Vault.Save(other);};
        await Assert.ThrowsAsync<ProfileConflictException>(()=>service.CheckAsync(0,true));
        await Assert.ThrowsAsync<ProfileEditException>(()=>service.PrepareStartAsync(0));
        Assert.Equal(2,gateway.Checks);Assert.Equal("Правка другого окна",Vault.Load().Profiles[1].Name);
    }
    [Theory]
    [InlineData("receive")][InlineData("status")][InlineData("update")]
    public async Task LateNetworkReplyDoesNotOverwriteConcurrentLocalEdit(string operation)
    {
        Populate();var gateway=new Gateway { Status=new(){AllowConnect=true,Revision=2,UpdateDocument="https://wdttplus.ru/c/abcdef"},Delivery=Update() };
        var service=new ManagedProfiles(Vault,gateway,new Clock());
        if(operation=="update") await service.CheckAsync(0);
        gateway.After=()=>{var other=Vault.Load();other.Profiles[1].Name="Другое окно";Vault.Save(other);};
        await Assert.ThrowsAsync<ProfileConflictException>(async()=>{if(operation=="status")await service.CheckAsync(0);else if(operation=="update")await service.UpdateAsync(0);else await service.ReceiveAsync(0,"https://wdttplus.ru/c/abcdef");});
        Assert.Equal("Другое окно",Vault.Load().Profiles[1].Name);Assert.Equal(1,Vault.Load().Profiles[0].Revision);
    }
    [Fact]
    public async Task CancellationAfterDeliveryPreservesOldStore()
    {
        Populate();var before=File.ReadAllBytes(Path.Combine(root,"profiles.dpapi"));using var cancel=new CancellationTokenSource();
        var service=new ManagedProfiles(Vault,new Gateway{After=cancel.Cancel,Delivery=Update()},new Clock());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.ReceiveAsync(0,"https://wdttplus.ru/c/abcdef",cancel.Token));
        Assert.Equal(before,File.ReadAllBytes(Path.Combine(root,"profiles.dpapi")));
    }
    [Fact]
    public async Task BrowserCompletionAppliesOnlyBoundUpdateAndDoesNotRepeatAction()
    {
        Populate();var gateway=new Gateway();var service=new ManagedProfiles(Vault,gateway,new Clock());
        var launch=await service.BeginAsync(0);Assert.Equal(1,gateway.Begins);
        gateway.Completion=("pending","");Assert.Equal("pending",await service.CompleteAsync(0,launch));Assert.Equal(0,gateway.Receives);
        gateway.Completion=("ready","https://wdttplus.ru/c/abcdef");gateway.Delivery=Update();
        Assert.Equal("ready",await service.CompleteAsync(0,launch));Assert.Equal(2,Vault.Load().Profiles[0].Revision);Assert.Equal(1,gateway.Begins);
        gateway.Delivery=Update(new string('x',32),3);
        await Assert.ThrowsAsync<ProfileEditException>(()=>service.CompleteAsync(0,launch));Assert.Equal(2,Vault.Load().Profiles[0].Revision);
    }
    [Fact]
    public async Task BrowserCompletionCannotApplyOtherProfilesDocument()
    {
        Populate(); var gateway = new Gateway { Delivery = Update(new string('z', 32)) };
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        var before = JsonSerializer.Serialize(Vault.Load());
        await Assert.ThrowsAsync<ProfileEditException>(() => service.CompleteAsync(0, gateway.Launch));
        Assert.Equal(before, JsonSerializer.Serialize(Vault.Load()));
        Assert.Equal(0, gateway.Begins);
    }
    [Fact]
    public async Task ForgottenOrReplacedBrowserOwnerCannotCompleteStaleWindow()
    {
        Populate(); var gateway = new Gateway { Delivery = Update() };
        var before = JsonSerializer.Serialize(Vault.Load());
        var service = new ManagedProfiles(Vault, gateway, new Clock());
        await Assert.ThrowsAsync<ProfileEditException>(() => service.CompleteAsync(0, gateway.Launch, browserOwner: Guid.NewGuid().ToString("D")));
        Assert.Equal(0, gateway.Completes); Assert.Equal(0, gateway.Receives);
        Assert.Equal(before, JsonSerializer.Serialize(Vault.Load()));
    }
    [Fact]
    public async Task ExpiredCompletionNeverContactsGateway()
    {
        Populate();var gateway=new Gateway();var service=new ManagedProfiles(Vault,gateway,new Clock());
        await Assert.ThrowsAsync<ProfileEditException>(()=>service.CompleteAsync(0,new(){CompletionExpires=1}));Assert.Equal(0,gateway.Completes);
    }
    [Fact]
    public void LocalSettingsCannotModifyProtectedRemoteConnectionOrIdentity()
    {
        Populate();var before=Vault.Load();var malicious=ProfileEdits.Clone(before).Profiles[0];
        malicious.Mode="vpn";malicious.Connection.Password="tampered";malicious.Binding="tampered";malicious.CapabilityKey="tampered";
        var after=ProfileEdits.ReplaceManagedLocal(before,malicious);
        Assert.Equal("vpn",after.Profiles[0].Mode);Assert.Equal(before.Profiles[0].Connection.Password,after.Profiles[0].Connection.Password);
        Assert.Equal(Binding,after.Profiles[0].Binding);Assert.Equal(Key,after.Profiles[0].CapabilityKey);
    }
    [Fact]
    public void ExplicitLocalForgetPreservesInstallationUuidAndOtherSlots()
    {
        Populate();string device=Vault.Load().DeviceId;var service=new ManagedProfiles(Vault,new Gateway());service.Forget(0);
        var after=Vault.Load();Assert.Equal(device,after.DeviceId);Assert.False(after.Profiles[0].Managed);Assert.Equal("",after.Profiles[0].CapabilityKey);
    }
    [Fact]
    public async Task UnmanagedStartIsIndependentOfRemoteService()
    {
        var store=Vault.Load();store.Profiles[0].Connection=new(){Host="vpn.example.org",Password="manual",Hashes="hash"};Vault.Save(store);
        var gateway=new Gateway { Error=new RemoteRequestException(false) };
        var start=await new ManagedProfiles(Vault,gateway).PrepareStartAsync(0);Assert.Equal("manual",start.Connection.Password);Assert.Equal(0,gateway.Checks);
    }
    [Fact]
    public async Task CliReceiptRequiresExplicitReplacementAndDoesNotPrintCredentials()
    {
        var gateway=new Gateway();var service=new ManagedProfiles(Vault,gateway,new Clock());var stdout=new StringWriter();var stderr=new StringWriter();
        var cli=new ManagedCommands(Vault,service,new StringReader("https://wdttplus.ru/c/abcdef\n"),stdout,stderr);
        Assert.Equal(2,await cli.RunAsync(["managed","receive","1","--stdin"]));Assert.Equal(0,gateway.Receives);
        Assert.Equal(0,await cli.RunAsync(["managed","receive","1","--stdin","--replace"]));Assert.Equal(1,gateway.Receives);
        Assert.DoesNotContain(Key,stdout.ToString()+stderr);Assert.DoesNotContain("/c/abcdef",stdout.ToString()+stderr);
    }
    [Fact]
    public async Task CliNeverBeginsBrowserActionWithoutExplicitFlag()
    {
        Populate();var gateway=new Gateway();var service=new ManagedProfiles(Vault,gateway,new Clock());int opened=0;
        var cli=new ManagedCommands(Vault,service,new StringReader(""),new StringWriter(),new StringWriter(),(launch,token)=>{opened++;return Task.FromResult(true);});
        Assert.Equal(2,await cli.RunAsync(["managed","continue","1"]));Assert.Equal(0,gateway.Begins);
        Assert.Equal(0,await cli.RunAsync(["managed","continue","1","--open-browser"]));Assert.Equal(1,gateway.Begins);Assert.Equal(1,opened);
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}

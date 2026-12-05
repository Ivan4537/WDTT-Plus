using System.Net;
using System.Text;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ManagedProfileActionTests : IDisposable
{
    private const string Binding = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Key = "kkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkk",
        SubmitToken = "ssssssssssssssssssssssssssssssss", ActionToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Payload = "opaque.synthetic.payload.123456789";
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-actions-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    { public byte[] Protect(byte[] b) => b.Select(x => (byte)(x ^ 0xab)).ToArray(); public byte[] Unprotect(byte[] b) => Protect(b); }
    private ProfileRepository Vault => new(root, new Protection());
    private sealed class Handler : HttpMessageHandler
    {
        public readonly Queue<(HttpStatusCode Status, string Body)> Replies = [];
        public readonly List<JsonElement> Requests = [];
        public Action? After;
        public Func<int, Task>? BeforeReply;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)); Requests.Add(doc.RootElement.Clone());
            if (BeforeReply != null) await BeforeReply(Requests.Count);
            var reply = Replies.Dequeue(); After?.Invoke();
            return new(reply.Status) { Content = new StringContent(reply.Body, Encoding.UTF8, "application/json") };
        }
        public void Reply(string body, HttpStatusCode status = HttpStatusCode.OK) => Replies.Enqueue((status, body));
    }
    private static object Exchange(bool available = true) => new { submit = new { available, token = SubmitToken },
        action = new { available, token = ActionToken, label = "Получить набор", message = "Ранее переданные значения" } };
    private static string Base() => JsonSerializer.Serialize(new { version = 1, type = "base", binding = Binding, profile_revision = 1,
        document = "wdtt://connect?v=1&host=vpn.example.org&password=synthetic&dtls=56000&wg=56001&local=9000",
        access = new { available = true, binding = Binding, key = Key, url = "https://wdttplus.ru/opaque/access", exchange = Exchange(),
            cached_action = new { available = true, payload = Payload, url = "https://example.org/exact?state=fixture", label = "Открыть", title = "Заголовок", message = "Инструкция", help_steps = "Шаги" } } });
    private static string Update(string binding = Binding, long revision = 2, string type = "update") => JsonSerializer.Serialize(new {
        version = 1, type, binding, profile_revision = revision,
        document = "wdtt://connect?v=1&dtls=56000&wg=56001&local=9000&hashes=new_fixture_hash" });
    private static string ExchangeReply(bool available = true) => JsonSerializer.Serialize(new { version = 1, exchange = Exchange(available) });
    private static string DocumentReply => "{\"version\":1,\"document\":\"https://wdttplus.ru/c/abcdef\"}";
    private void Populate() { var store = ManagedProfiles.Apply(Vault.Load(), 0, RemoteDocuments.Parse(Base())); store.Profiles[0].Connection.Hashes = "old_fixture_hash"; Vault.Save(store); }
    [Fact]
    public async Task ReceiptOfflineRecoverySubmissionAndBoundUpdateUseSameDeviceAndNoRpc()
    {
        var handler = new Handler(); using var gateway = new RemoteGateway(handler); var managed = new ManagedProfiles(Vault, gateway);
        handler.Reply(Base()); await managed.ReceiveAsync(0,"https://wdttplus.ru/c/abcdef");
        string device = Vault.Load().DeviceId; var recovery = managed.CachedAction(0); managed.ValidateCachedAction(0, recovery);
        Assert.Single(handler.Requests); Assert.Equal(Payload, recovery.Action.Payload);
        Assert.DoesNotContain(Payload, recovery.ToString());
        handler.Reply(ExchangeReply()); await managed.SubmitAsync(0, "one_fixture_hash,second_fixture_hash,one_fixture_hash");
        var submission = handler.Requests[1]; Assert.Equal(SubmitToken, submission.GetProperty("action").GetString());
        Assert.Equal(new[] {"one_fixture_hash","second_fixture_hash"}, submission.GetProperty("values").EnumerateArray().Select(x=>x.GetString()));
        Assert.False(submission.TryGetProperty("operation",out _)); Assert.Equal(0, submission.GetProperty("profile_revision").GetInt64());
        Assert.Equal("",Vault.Load().Profiles[0].Connection.Hashes);
        handler.Reply(DocumentReply); handler.Reply(Update()); await managed.InvokeAsync(0);
        Assert.Equal(ActionToken,handler.Requests[2].GetProperty("action").GetString()); Assert.Empty(handler.Requests[2].GetProperty("values").EnumerateArray());
        Assert.All(handler.Requests,x=>Assert.Equal(device,x.GetProperty("device").GetString()));
        Assert.Equal("new_fixture_hash",Vault.Load().Profiles[0].Connection.Hashes);Assert.Equal(2,Vault.Load().Profiles[0].Revision);
        Assert.Equal(Payload,Vault.Load().Profiles[0].CachedAction.Payload); Assert.Equal(4,handler.Requests.Count);
    }
    [Fact]
    public async Task ExplicitEmptySetReplacesRemoteSetAndDoesNotEraseLocalConnection()
    {
        Populate(); var handler = new Handler(); handler.Reply(ExchangeReply(false)); using var gateway = new RemoteGateway(handler);
        await new ManagedProfiles(Vault,gateway).SubmitAsync(0, " \n");
        Assert.Empty(handler.Requests.Single().GetProperty("values").EnumerateArray());
        Assert.Equal("old_fixture_hash",Vault.Load().Profiles[0].Connection.Hashes); Assert.False(Vault.Load().Profiles[0].Exchange.SubmitAvailable);
    }
    [Theory]
    [InlineData("one,two,three,four,five")] [InlineData("malformed!")] [InlineData("https://example.org/steal")]
    public async Task InvalidCompleteSetNeverReachesNetwork(string values)
    {
        Populate();var handler=new Handler();using var gateway=new RemoteGateway(handler);
        await Assert.ThrowsAsync<ProfileEditException>(()=>new ManagedProfiles(Vault,gateway).SubmitAsync(0,values)); Assert.Empty(handler.Requests);
    }
    [Theory]
    [InlineData("submit")] [InlineData("invoke")]
    public async Task MissingPermissionPreventsAction(string operation)
    {
        Populate();var store=Vault.Load();store.Profiles[0].Exchange=new();Vault.Save(store);var handler=new Handler();using var gateway=new RemoteGateway(handler);
        var managed=new ManagedProfiles(Vault,gateway);
        await Assert.ThrowsAsync<ProfileEditException>(async()=>{if(operation=="submit")await managed.SubmitAsync(0,"new_hash");else await managed.InvokeAsync(0);});
        Assert.Empty(handler.Requests);
    }
    [Theory]
    [InlineData("submit")] [InlineData("invoke")]
    public async Task ConcurrentEditCannotBeOverwrittenByActionReply(string operation)
    {
        Populate();var handler=new Handler();handler.Reply(operation=="submit"?ExchangeReply():DocumentReply);
        handler.After=()=>{var other=Vault.Load();other.Profiles[1].Name="Другое окно";Vault.Save(other);};using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);
        await Assert.ThrowsAsync<ProfileEditException>(async()=>{if(operation=="submit")await managed.SubmitAsync(0,"new_hash");else await managed.InvokeAsync(0);});
        Assert.Single(handler.Requests); Assert.Equal("Другое окно",Vault.Load().Profiles[1].Name); Assert.Equal(1,Vault.Load().Profiles[0].Revision);
    }
    [Theory]
    [InlineData("submit")] [InlineData("invoke")]
    public async Task CancellationAndUnknownNetworkResultNeverRepeatAction(string operation)
    {
        Populate();var handler=new Handler();handler.Reply(operation=="submit"?ExchangeReply():DocumentReply);using var cancel=new CancellationTokenSource();handler.After=cancel.Cancel;
        using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);byte[] before=File.ReadAllBytes(Path.Combine(root,"profiles.dpapi"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>{if(operation=="submit")await managed.SubmitAsync(0,"new_hash",cancel.Token);else await managed.InvokeAsync(0,cancel.Token);});
        Assert.Single(handler.Requests);Assert.Equal(before,File.ReadAllBytes(Path.Combine(root,"profiles.dpapi")));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TemporaryFailurePreservesOfflineActionAndAuthoritativeDenialRevokesIt(bool authoritative)
    {
        Populate();var handler=new Handler();handler.Reply("{}",authoritative?HttpStatusCode.Forbidden:HttpStatusCode.ServiceUnavailable);
        using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);
        var error=await Assert.ThrowsAsync<RemoteRequestException>(()=>managed.SubmitAsync(0,"new_hash"));Assert.Equal(authoritative,error.Authoritative);Assert.Single(handler.Requests);
        if(authoritative){Assert.Throws<ProfileEditException>(()=>managed.CachedAction(0));Assert.False(Vault.Load().Profiles[0].LastAllowConnect);Assert.False(Vault.Load().Profiles[0].Exchange.ActionAvailable);}
        else Assert.Equal(Payload,managed.CachedAction(0).Action.Payload);
    }
    [Theory]
    [InlineData("wrong-binding")] [InlineData("old-revision")] [InlineData("base")]
    public async Task InvokeAppliesOnlyCurrentBindingNondecreasingRevisionAndUpdateKind(string kind)
    {
        Populate();var handler=new Handler();handler.Reply(DocumentReply);
        handler.Reply(kind=="base"?Base():Update(kind=="wrong-binding"?new string('z',32):Binding,kind=="old-revision"?0:2));
        using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);
        // Revision zero is legacy unspecified, so use an existing revision 3 to test rollback to 2.
        if(kind=="old-revision"){var store=Vault.Load();store.Profiles[0].Revision=3;Vault.Save(store);handler.Replies.Clear();handler.Reply(DocumentReply);handler.Reply(Update(revision:2));}
        await Assert.ThrowsAsync<ProfileEditException>(()=>managed.InvokeAsync(0));Assert.Equal("old_fixture_hash",Vault.Load().Profiles[0].Connection.Hashes);
    }
    [Fact]
    public void LateConfirmationCannotExecuteRotatedOrForgottenAction()
    {
        Populate();using var gateway=new RemoteGateway(new Handler());var managed=new ManagedProfiles(Vault,gateway);var cached=managed.CachedAction(0);
        var store=Vault.Load();store.Profiles[0].CachedAction=new(){Available=true,Payload=Payload,Url="https://example.org/rotated",Label="Открыть"};Vault.Save(store);
        Assert.Throws<ProfileEditException>(()=>managed.ValidateCachedAction(0,cached));managed.Forget(0);Assert.Throws<ProfileEditException>(()=>managed.CachedAction(0));
    }
    [Theory]
    [InlineData("submit")] [InlineData("status")]
    public async Task DenialRevokesSameCapabilityWithoutOverwritingConcurrentUnrelatedEdit(string operation)
    {
        Populate();var handler=new Handler();handler.Reply("{}",HttpStatusCode.Forbidden);
        handler.After=()=>{var edited=Vault.Load();edited.Profiles[1].Name="Сохранено другим окном";Vault.Save(edited);};
        using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);
        await Assert.ThrowsAsync<RemoteRequestException>(async()=>{if(operation=="submit")await managed.SubmitAsync(0,"new_hash");else await managed.CheckAsync(0);});
        Assert.Single(handler.Requests);Assert.Equal("Сохранено другим окном",Vault.Load().Profiles[1].Name);
        Assert.Throws<ProfileEditException>(()=>managed.CachedAction(0));Assert.False(Vault.Load().Profiles[0].LastAllowConnect);Assert.False(Vault.Load().Profiles[0].Exchange.ActionAvailable);
    }
    [Fact]
    public async Task ExchangeConfirmationCannotSubmitToReplacedCapability()
    {
        Populate();var handler=new Handler();using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);var selection=managed.SelectExchange(0);
        var store=Vault.Load();store.Profiles[0].CapabilityKey=new string('r',32);Vault.Save(store);
        await Assert.ThrowsAsync<ProfileEditException>(()=>managed.SubmitAsync(0,"new_hash",selection:selection));Assert.Empty(handler.Requests);
    }
    [Fact]
    public async Task RapidRepeatedActionUsesOneDocumentAndRejectsStaleSelectionBeforeNetwork()
    {
        Populate(); var handler = new Handler(); using var gateway = new RemoteGateway(handler);
        var managed = new ManagedProfiles(Vault, gateway); var selection = managed.SelectExchange(0);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.BeforeReply = async count => { if (count == 1) { entered.SetResult(); await release.Task; } };
        handler.Reply(DocumentReply);
        handler.Reply(JsonSerializer.Serialize(new { version = 1, type = "update", binding = Binding, profile_revision = 2,
            document = "wdtt://connect?v=1&dtls=56000&wg=56001&local=9000&hashes=new_fixture_hash",
            access = new { available = true, binding = Binding, key = Key, url = "https://wdttplus.ru/opaque/access",
                exchange = new { submit = new { available = true, token = SubmitToken },
                    action = new { available = true, token = new string('r', 32), label = "Обновлённое действие", message = "Новые данные" } } } }));
        var first = managed.InvokeAsync(0, selection: selection);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var repeated = managed.InvokeAsync(0, selection: selection);
        release.SetResult(); await first;
        await Assert.ThrowsAsync<ProfileEditException>(() => repeated);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("windows", handler.Requests[1].GetProperty("platform").GetString());
        Assert.Contains(Binding, handler.Requests[1].GetProperty("bindings").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("new_fixture_hash", Vault.Load().Profiles[0].Connection.Hashes);
    }
    [Fact]
    public async Task ReplacementDuringDocumentDownloadCannotOverwriteAnotherProfile()
    {
        Populate(); var handler = new Handler(); handler.Reply(DocumentReply); handler.Reply(Update());
        handler.After = () => { if (handler.Requests.Count == 2) {
            var current = Vault.Load(); current.Profiles[0] = new Profile { Slot = 0, Name = "Другое подключение" }; Vault.Save(current);
        } };
        using var gateway = new RemoteGateway(handler); var managed = new ManagedProfiles(Vault, gateway);
        await Assert.ThrowsAsync<ProfileConflictException>(() => managed.InvokeAsync(0));
        Assert.Equal(2, handler.Requests.Count); Assert.False(Vault.Load().Profiles[0].Managed);
        Assert.Equal("Другое подключение", Vault.Load().Profiles[0].Name);
        Assert.Empty(Vault.Load().Profiles[0].Connection.Hashes);
    }
    [Fact]
    public async Task CachedActionAndExchangeSecretsStayProtectedAndCannotBeExported()
    {
        Populate();using var gateway=new RemoteGateway(new Handler());var managed=new ManagedProfiles(Vault,gateway);var p=Vault.Load().Profiles[0];
        string file=Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root,"profiles.dpapi")));
        foreach(string secret in new[]{Payload,SubmitToken,ActionToken,Key})Assert.DoesNotContain(secret,file);
        Assert.Equal("[redacted] [redacted] [redacted]",ManagedProfiles.Redaction(p).Clean(Payload+" "+SubmitToken+" "+ActionToken));
        Assert.Throws<ProfileEditException>(()=>ProfileEdits.Copy(Vault.Load(),0,1));Assert.Throws<ProfileEditException>(()=>ProfileEdits.ExportConnection(Vault.Load(),0));
        var stdout=new StringWriter();var stderr=new StringWriter();int copies=0,opens=0;
        var cli=new ManagedCommands(Vault,managed,new StringReader(""),stdout,stderr,(launch,t)=>{opens++;Assert.Equal("https://example.org/exact?state=fixture",launch.Url);return Task.FromResult(true);},(payload,t)=>{copies++;Assert.Equal(Payload,payload);return Task.FromResult(true);});
        Assert.Equal(2,await cli.RunAsync(["managed","recovery","1","--copy","--open-browser"]));Assert.Equal(0,copies);
        Assert.Equal(0,await cli.RunAsync(["managed","recovery","1","--copy","--open-browser","--confirm"]));Assert.Equal(1,copies);Assert.Equal(1,opens);
        foreach(string secret in new[]{Payload,SubmitToken,ActionToken,Key})Assert.DoesNotContain(secret,stdout+stderr.ToString());
    }
    [Fact]
    public async Task FailedClipboardNeverOpensBrowserAndCliExchangeRequiresConfirmation()
    {
        Populate();var handler=new Handler();using var gateway=new RemoteGateway(handler);var managed=new ManagedProfiles(Vault,gateway);int opens=0;
        var cli=new ManagedCommands(Vault,managed,new StringReader("new_hash"),new StringWriter(),new StringWriter(),(l,t)=>{opens++;return Task.FromResult(true);},(p,t)=>Task.FromResult(false));
        Assert.Equal(2,await cli.RunAsync(["managed","recovery","1","--copy","--open-browser","--confirm"]));Assert.Equal(0,opens);
        Assert.Equal(2,await cli.RunAsync(["managed","exchange-send","1","--stdin"]));Assert.Empty(handler.Requests);
        handler.Reply(ExchangeReply());Assert.Equal(0,await cli.RunAsync(["managed","exchange-send","1","--stdin","--confirm"]));Assert.Single(handler.Requests);
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}

using System.Net;
using System.Text;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RemoteGatewayTests
{
    private sealed class Handler(HttpStatusCode status,string response) : HttpMessageHandler
    {
        public int Count;public string Payload="";public Uri? Url;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken t)
        {Count++;Url=r.RequestUri;Payload=await r.Content!.ReadAsStringAsync(t);return new(status){Content=new StringContent(response,Encoding.UTF8,"application/json")};}
    }
    private static Profile Profile() => new(){CapabilityKey=new string('k',32),CapabilityUrl="https://wdttplus.ru/opaque/access",Revision=7};
    [Fact]
    public async Task SendsWindowsPlatformAndPersistentDeviceWithoutLeakingIntoOutput()
    {
        string body=JsonSerializer.Serialize(new{version=1,type="base",document="wdtt://connect?v=1&host=vpn.example.org&password=synthetic&dtls=56000&wg=56001&local=9000"});
        var handler=new Handler(HttpStatusCode.OK,body);using var gateway=new RemoteGateway(handler);Guid id=Guid.NewGuid();
        await gateway.ReceiveAsync("https://wdttplus.ru/c/abcdef?open=123",id,[],default);
        using var request=JsonDocument.Parse(handler.Payload);Assert.Equal("windows",request.RootElement.GetProperty("platform").GetString());
        Assert.Equal(id.ToString("D"),request.RootElement.GetProperty("device").GetString());Assert.Equal("https://wdttplus.ru/c/abcdef",handler.Url!.AbsoluteUri);
    }
    [Theory]
    [InlineData(301,false)][InlineData(403,true)][InlineData(410,true)][InlineData(500,false)]
    public async Task HttpDenialAndNetworkAvailabilityRemainDistinctWithoutRedirectOrRetry(int status,bool authoritative)
    {
        var handler=new Handler((HttpStatusCode)status,"{\"detail\":\"synthetic\"}");using var gateway=new RemoteGateway(handler);
        var error=await Assert.ThrowsAsync<RemoteRequestException>(()=>gateway.StatusAsync(Profile(),Guid.NewGuid(),default));
        Assert.Equal(authoritative,error.Authoritative);Assert.Equal(1,handler.Count);Assert.DoesNotContain("synthetic",error.Message);
    }
    [Fact]
    public async Task ResponseAndDeviceAreBoundedBeforeParsing()
    {
        var handler=new Handler(HttpStatusCode.OK,new string('x',RemoteDocuments.MaxResponseBytes+1));using var gateway=new RemoteGateway(handler);
        await Assert.ThrowsAsync<RemoteRequestException>(()=>gateway.StatusAsync(Profile(),Guid.NewGuid(),default));Assert.Equal(1,handler.Count);
        await Assert.ThrowsAsync<ArgumentException>(()=>gateway.StatusAsync(Profile(),Guid.Empty,default));Assert.Equal(1,handler.Count);
    }
    [Theory]
    [InlineData(403,true)][InlineData(500,false)]
    public async Task OversizedBodyDoesNotTurnDefinitiveDenialIntoTemporaryFailure(int status,bool authoritative)
    {
        var handler=new Handler((HttpStatusCode)status,new string('x',RemoteDocuments.MaxResponseBytes+1));using var gateway=new RemoteGateway(handler);
        var error=await Assert.ThrowsAsync<RemoteRequestException>(()=>gateway.StatusAsync(Profile(),Guid.NewGuid(),default));
        Assert.Equal(authoritative,error.Authoritative);Assert.Equal(1,handler.Count);
    }
    private sealed class SlowBody : Stream
    {
        public bool ReadObserved, CancelObserved;
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();public override long Position{get=>0;set=>throw new NotSupportedException();}
        public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken token=default){ReadObserved=true;try{await Task.Delay(Timeout.Infinite,token);return 0;}finally{CancelObserved=token.IsCancellationRequested;}}
        public override void Flush(){}public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();
        public override void SetLength(long v)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
    }
    private sealed class SlowHandler : HttpMessageHandler
    {
        public readonly SlowBody Body=new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(Body)});
    }
    [Fact]
    public async Task DeadlineIncludesResponseBodyAfterHeadersHaveArrived()
    {
        var handler=new SlowHandler();using var gateway=new RemoteGateway(handler,TimeSpan.FromMilliseconds(100));
        var error=await Assert.ThrowsAsync<RemoteRequestException>(()=>gateway.StatusAsync(Profile(),Guid.NewGuid(),default).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(error.Authoritative);Assert.True(handler.Body.ReadObserved);Assert.True(handler.Body.CancelObserved);
    }
    [Fact]
    public async Task ServiceAddressCannotExfiltrateCapabilityToDifferentOrigin()
    {
        var handler=new Handler(HttpStatusCode.OK,"{}");using var gateway=new RemoteGateway(handler);var p=Profile();p.CapabilityUrl="https://example.org/steal";
        await Assert.ThrowsAsync<ProfileEditException>(()=>gateway.StatusAsync(p,Guid.NewGuid(),default));Assert.Equal(0,handler.Count);
    }
}

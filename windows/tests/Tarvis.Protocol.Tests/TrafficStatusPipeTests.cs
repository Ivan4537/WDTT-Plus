using System.Text.Json;
using Tarvis.Protocol;
namespace Tarvis.Protocol.Tests;

public sealed class TrafficStatusPipeTests
{
    [Theory]
    [InlineData("available")][InlineData("quota_exhausted")][InlineData("quota_download_exhausted")]
    [InlineData("quota_upload_exhausted")][InlineData("quota_both_exhausted")][InlineData("paused")]
    public async Task SnapshotCarriesOnlyAvailabilityAcrossTheStrictPipe(string status)
    {
        var response=new RpcResponse(PipeProtocol.Version,Guid.NewGuid(),true,"ok",
            new ServiceSnapshot("vpn_ready",0,1,"vpn","ethernet",[],TrafficStatus:status));
        using var stream=new MemoryStream();
        await PipeProtocol.WriteAsync(stream,response,CancellationToken.None);
        stream.Position=0;
        var read=await PipeProtocol.ReadAsync<RpcResponse>(stream,CancellationToken.None);
        Assert.Equal(status,read.Snapshot!.TrafficStatus);
        Assert.Equal("vpn_ready",read.Snapshot.State);
        string json=JsonSerializer.Serialize(response,PipeProtocol.Json);
        Assert.DoesNotContain("quotaBytes",json);
        Assert.DoesNotContain("usedBytes",json);
        using var doc=JsonDocument.Parse(json);
        Assert.Equal(PipeProtocol.Version,doc.RootElement.GetProperty("version").GetInt32());
    }
}

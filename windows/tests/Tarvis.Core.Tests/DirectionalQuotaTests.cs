using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;
namespace Tarvis.Core.Tests;

public sealed class DirectionalQuotaTests
{
    [Fact]
    public void TransferPreservesDirectionsAndLegacyDebtWithANewVersion()
    {
        var limits=new ClientLimits {QuotaMode="split",DownloadQuotaBytes=5000,UploadQuotaBytes=6000,UsedBytes=5000,DownloadUsedBytes=1000};
        Assert.True(limits.Exhausted); Assert.Equal(4000,limits.Unattributed);
        var client=new ClientTransfer {Password="ABCDEFGHJKLMNPQR",Limits=limits};
        string encoded=TransferDocuments.EncodeClient(client);
        using var doc=JsonDocument.Parse(encoded); Assert.Equal(3,doc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(limits,TransferDocuments.DecodeClient(encoded).Limits);
        Assert.Throws<FormatException>(()=>TransferDocuments.DecodeClient(encoded.Replace("\"version\":3","\"version\":2")));
        Assert.Contains("учтён в обеих",ClientAdministration.DescribeLimits(limits));
        var old=new AdminClientInfo {Password=client.Password,LimitsSupported=true};
        Assert.Throws<ArgumentException>(()=>AdminOperation.SetClientLimits(old,limits,false));
        var current=new AdminClientInfo {Password=old.Password,LimitsSupported=true,Limits=limits with {Version=2}};
        var args=AdminOperation.SetClientLimits(current,limits,false).Arguments;
        Assert.Contains("--quota-mode",args);Assert.Contains("--download-quota-bytes",args);
        Assert.DoesNotContain("--quota-used-bytes",args);Assert.DoesNotContain("--reset-quota",args);
    }
    [Theory]
    [InlineData("quota_both_exhausted")][InlineData("quota_exhausted")][InlineData("quota_download_exhausted")][InlineData("quota_upload_exhausted")][InlineData("paused")]
    public void ConfirmedPolicySurvivesPollingAndRestoresWithoutAReconnect(string status)
    {
        var start=new StartRequest {Mode="vpn"};
        var item=RuntimeEvents.Parse("TRAFFIC_STATUS_V1|"+status,start,false);
        Assert.NotNull(item);Assert.Equal("traffic_status",item.Kind);Assert.Equal("warning",item.Level);
        Assert.Null(RuntimeEvents.Parse("TRAFFIC_STATUS_V1|"+status+"|secret",start,false));
        Assert.Null(RuntimeEvents.Parse("TRAFFIC_STATUS_V1|"+status,start,true));
        var snapshot=new ServiceSnapshot("vpn_ready",0,1,"vpn","ethernet",[],InstanceId:Guid.NewGuid(),TrafficStatus:status);
        Assert.Contains("администратору",ConnectionPresentation.Summary(snapshot));
        Assert.Equal("Отключить",ConnectionPresentation.RuntimeAction(snapshot));
        var notices=new ConnectionNoticeState();
        Assert.Equal("warning",notices.Update(snapshot)!.Level);
        Assert.Null(notices.Update(snapshot));
        Assert.Contains("разрешена",notices.Update(snapshot with {TrafficStatus="available"})!.Text);
        Assert.Null(notices.Update(snapshot with {TrafficStatus="available"}));
    }
}

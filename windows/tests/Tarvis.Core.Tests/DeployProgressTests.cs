using System.Text;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class DeployProgressTests
{
    private sealed class Observer(bool fail = false) : IProgress<DeployProgress>
    {
        public readonly List<DeployProgress> Stages = [];
        public void Report(DeployProgress value) { if (fail) throw new InvalidOperationException(); Stages.Add(value); }
    }
    [Fact] public void FragmentedOutputRecognizesOnlyCompleteKnownMarkers()
    {
        var observer = new Observer(); var output = new DeployProgressOutput(observer);
        foreach (byte value in Encoding.ASCII.GetBytes("WDTT_DEPLOY_PROGRESS_V1|safety\r\nWDTT_DEPLOY_PROGRESS_V1|unknown\nWDTT_DEPLOY_APPLY=ok\nWDTT_DEPLOY_PROGRESS_V1|start\n"))
            output.Append([value]);
        Assert.Equal([45, 75], observer.Stages.Select(x => x.Percent));
    }
    [Fact] public void OversizedAndUnterminatedLinesDoNotEmitStages()
    {
        var observer = new Observer(); var output = new DeployProgressOutput(observer);
        output.Append(Encoding.ASCII.GetBytes(new string('x', 200) + "WDTT_DEPLOY_PROGRESS_V1|start\nWDTT_DEPLOY_PROGRESS_V1|install"));
        Assert.Empty(observer.Stages);
    }
    [Fact] public void OnlyKnownMarkersAreRemovedFromTheStrictTerminalReply()
    {
        Assert.Equal("WDTT_DEPLOY_APPLY=ok\n", DeployProgressOutput.Result("WDTT_DEPLOY_PROGRESS_V1|install\nWDTT_DEPLOY_APPLY=ok\n"));
        Assert.Contains("unknown", DeployProgressOutput.Result("WDTT_DEPLOY_PROGRESS_V1|unknown\nWDTT_DEPLOY_APPLY=ok\n"));
        Assert.Contains("xWDTT", DeployProgressOutput.Result("xWDTT_DEPLOY_PROGRESS_V1|start\n"));
    }
    [Fact] public void DetachedUiCannotInterruptTheTransaction()
    {
        DeployProgress.Report(new Observer(fail: true), "install");
        new DeployProgressOutput(new Observer(fail: true)).Append("WDTT_DEPLOY_PROGRESS_V1|start\n"u8);
    }
}

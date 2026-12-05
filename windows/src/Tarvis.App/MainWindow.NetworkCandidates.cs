using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private IReadOnlyList<ProxyNetworkBinding>? networkCandidates;
    private Task<bool>? networkLoad;
    private bool loadingNetworkCandidates;
    private long networkCandidatesAt;
    private IReadOnlyList<ProxyNetworkBinding> CurrentNetworks()
    {
        // The normal app never needs administrative COM access. Adapter roles
        // come from the ACL-protected service; local enumeration is a fallback.
        if (!loadingNetworkCandidates && Environment.TickCount64 - networkCandidatesAt > 2000 && !closing)
            _ = LoadNetworkCandidatesAsync();
        return networkCandidates ?? ProxyNetworks.Read(includeSharing: false, includeUnavailable: true);
    }
    private Task<bool> LoadNetworkCandidatesAsync() =>
        networkLoad is { IsCompleted: false } pending ? pending : networkLoad = ReadNetworkCandidatesAsync();

    private async Task<bool> ReadNetworkCandidatesAsync()
    {
        loadingNetworkCandidates = true; networkCandidatesAt = Environment.TickCount64;
        try
        {
            var reply = await client.CallAsync(new() { Operation = "networks" });
            if (closing || !reply.Ok || reply.Networks == null) return false;
            networkCandidates = reply.Networks.Select(value => new ProxyNetworkBinding(value.InterfaceId, value.Name, value.Address, value.AllowedCidr)
                { Kind = value.Kind, HasGateway = value.HasGateway, State = value.State }).ToArray();
            RefreshProxyNetworks(); RefreshVpnSharingNetworks();
            return true;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) { return false; }
        finally { loadingNetworkCandidates = false; networkCandidatesAt = Environment.TickCount64; }
    }
    private ProxyNetworkBinding? CurrentNetwork(string id) => CurrentNetworks().FirstOrDefault(value => value.InterfaceId == id);
    private void NetworksChanged()
    {
        networkCandidates = null; networkCandidatesAt = 0;
        RefreshProxyNetworks(); RefreshVpnSharingNetworks();
    }
}

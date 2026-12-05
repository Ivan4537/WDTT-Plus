using Tarvis.Protocol;

namespace Tarvis.Core;

public static class OptionalActionNavigation
{
    public static string? Destination(RemoteOptionalAction source, IEnumerable<RemoteOptionalAction> catalog)
    {
        var targets = catalog.Where(x => x.ButtonVisible && x.Placement is "tunnel" or "about").ToArray();
        if (source.DetailsPlacement is "tunnel" or "about" && targets.Any(x => x.Placement == source.DetailsPlacement)) return source.DetailsPlacement;
        return targets.FirstOrDefault(candidate =>
            (candidate.Url.Length > 0 && candidate.Url == source.Url ||
             candidate.Fallback.Length > 0 && candidate.Fallback == source.Fallback))?.Placement;
    }
}

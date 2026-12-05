using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public static class RoutingProfileCopy
{
    public static bool IsDefault(RoutingOptions value) => value.Mode == "all" && value.Rules.Length == 0 &&
        value.Dns.Length == 0 && value.Applications.Mode == "all" && value.Applications.Paths.Length == 0;
    public static bool Equal(RoutingOptions left, RoutingOptions right) =>
        JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
    public static bool NeedsConfirmation(RoutingOptions destination, RoutingOptions source) =>
        !IsDefault(destination) && !Equal(destination, source);

    public static ProfileStore Create(ProfileStore before, int source, int destination, RoutingOptions routing)
    {
        before.Validate();
        if (source is < 0 or > 2 || destination is < 0 or > 2 || source == destination)
            throw new ProfileEditException("Выберите другой профиль.");
        RoutingRules.Validate(routing);
        var candidate = ProfileEdits.Clone(before);
        // Include inactive lists. Credentials, remote bindings, SSH and trusted
        // networks are separate profile data and do not participate in this copy.
        candidate.Profiles[destination].Routing = JsonSerializer.Deserialize<RoutingOptions>(JsonSerializer.Serialize(routing))!;
        candidate.Validate(); return candidate;
    }
}

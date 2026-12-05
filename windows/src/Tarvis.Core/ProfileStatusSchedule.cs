namespace Tarvis.Core;

// Read-only status polling is separate from starting an action or a transport.
// A single selected binding is checked; ordinary profiles never participate.
public sealed class ProfileStatusSchedule(TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> attempts = [];
    public bool TryBegin(Profile profile, bool interaction)
    {
        if (!profile.Managed) return false;
        var now = clock.GetUtcNow();
        var interval = interaction ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5);
        if (attempts.TryGetValue(profile.Binding, out var previous) && now - previous < interval) return false;
        attempts[profile.Binding] = now; return true;
    }
    public void Observed(Profile profile)
    { if (profile.Managed) attempts[profile.Binding] = clock.GetUtcNow(); }
}

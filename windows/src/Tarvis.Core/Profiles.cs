using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class Profile
{
    [JsonRequired] public int Slot { get; set; }
    public string Name { get; set; } = "";
    [JsonRequired] public ConnectionSettings Connection { get; set; } = new();
    public int Workers { get; set; } = 9;
    public int ProxyPort { get; set; } = 1080;
    public string Mode { get; set; } = "vpn";
    public bool StreamOnly { get; set; }
    public string Sni { get; set; } = "";
    public RuntimeOptions Options { get; set; } = new();
    public RoutingOptions Routing { get; set; } = new();
    public TrustedNetworkOptions TrustedNetworks { get; set; } = new();
    public ServerAccess? Server { get; set; }
    public bool Managed { get; set; }
    public long Revision { get; set; }
    public string Binding { get; set; } = "";
    // Local browser ownership. Empty on an older vault until its first use.
    // Never exported with a connection or copied to another profile.
    public string BrowserId { get; set; } = "";
    // Local to this profile incarnation, never part of a connection export.
    private bool vkAuthorized;
    public bool VkAuthorized { get => vkAuthorized; set { vkAuthorized = value; if (value) VkTeams = false; } }
    public bool VkTeams { get; set; }
    public bool VkAccountNoticeShown { get; set; }
    public string TeamsProfileId { get; set; } = "";
    public static Profile Empty(int slot) => new() { Slot = slot, VkTeams = true, TeamsProfileId = Guid.NewGuid().ToString("D") };
    public bool VkPowerWarningShown { get; set; }
    public string VkAccountId { get; set; } = "";
    public string CapabilityKey { get; set; } = "";
    public string CapabilityUrl { get; set; } = "";
    public string ContinuationKey { get; set; } = "";
    public string ContinuationUrl { get; set; } = "";
    public long ContinuationExpires { get; set; }
    public bool? LastAllowConnect { get; set; }
    public long PendingRevision { get; set; }
    public long AccessCheckedAt { get; set; }
    public CachedRemoteAction CachedAction { get; set; } = new();
    public RemoteProfileExchange Exchange { get; set; } = new();
    public override string ToString() => "Profile [protected]";
    public string DisplayName => string.IsNullOrEmpty(Name) ? $"VPN {Slot + 1}" : ProfileNamePresentation.Parse(Name).Text;
}

public sealed class ProfileStore
{
    public long StorageRevision { get; set; }
    public bool DefaultModeInitialized { get; set; }
    public bool VkModeInitialized { get; set; }
    [JsonRequired] public string DeviceId { get; set; } = Guid.NewGuid().ToString("D");
    [JsonRequired] public int SelectedSlot { get; set; }
    [JsonRequired] public List<Profile> Profiles { get; set; } = Enumerable.Range(0, 3).Select(Profile.Empty).ToList();
    internal bool InitializeDefaultMode()
    {
        bool changed = !VkModeInitialized;
        if (!VkModeInitialized)
        {
            foreach (var p in Profiles)
            {
                if (!p.Managed && !p.VkAuthorized && p.VkAccountId.Length == 0 && p.Connection.Host.Length == 0 && p.Connection.Password.Length == 0 && p.Connection.Hashes.Length == 0) p.VkTeams = true;
                if (p.TeamsProfileId.Length == 0) p.TeamsProfileId = Guid.NewGuid().ToString("D");
            }
            VkModeInitialized = true;
        }
        if (DefaultModeInitialized) return changed;
        // Earlier defaults were persisted even for unused slots. Apply the new
        // default once; later explicit proxy choices, including drafts, survive.
        foreach (var profile in Profiles)
            if (!profile.Managed && profile.Connection.Host.Length == 0 &&
                profile.Connection.Password.Length == 0 && profile.Connection.Hashes.Length == 0)
                profile.Mode = "vpn";
        DefaultModeInitialized = true;
        return true;
    }
    public void Validate()
    {
        if (StorageRevision < 0 || !Guid.TryParseExact(DeviceId, "D", out var id) || id == Guid.Empty || SelectedSlot is < 0 or > 2 || Profiles == null || Profiles.Count != 3 || Profiles.Any(p => p == null) ||
            !Profiles.Select(p => p.Slot).SequenceEqual([0, 1, 2]) ||
            Profiles.Any(p => p.BrowserId != "" && (!Guid.TryParseExact(p.BrowserId, "D", out var browserId) || browserId == Guid.Empty)) ||
            Profiles.Any(p => p.VkTeams && p.VkAuthorized || p.TeamsProfileId.Length > 0 && (!Guid.TryParseExact(p.TeamsProfileId, "D", out var teamsId) || teamsId == Guid.Empty)) ||
            Profiles.Any(p => p.VkAccountId != "" && (!Guid.TryParseExact(p.VkAccountId, "D", out var accountId) || accountId == Guid.Empty))) throw new InvalidDataException("Profile store invalid");
    }
    public override string ToString() => "ProfileStore [protected]";
}

public static class StartValidation
{
    public static void Validate(StartRequest value, bool checkHashes = false)
    {
        var c = value.Connection;
        if (value.Slot is < 0 or > 2 || !Guid.TryParseExact(value.DeviceId, "D", out var id) || id == Guid.Empty ||
            !ConnectionLink.ValidHost(c.Host) || c.DtlsPort is < 1 or > 65535 || c.WgPort is < 1 or > 65535 ||
            c.LocalPort is < 1 or > 65535 || value.ProxyPort is < 1024 or > 65535 ||
            c.Password.Length is < 1 or > 1024 || c.Password.Any(char.IsControl) || c.Password.Contains('|')) throw new ArgumentException("Invalid connection settings");
        string? hashes = VkHashes.Normalize(c.Hashes);
        if (value.VkTeams && checkHashes) throw new ArgumentException("Guest mode does not use hashes");
        if (!value.VkTeams && (string.IsNullOrEmpty(hashes) || hashes.Split(',').Length > 4)) throw new ArgumentException("One to four hashes required");
        if (value.Workers is < 9 or > 108 || value.Workers % 9 != 0 ||
            (c.MaxWorkers != 0 && (c.MaxWorkers is < 9 or > 108 || c.MaxWorkers % 9 != 0 || value.Workers > c.MaxWorkers))) throw new ArgumentException("Invalid worker policy");
        if (value.Mode is not ("vpn" or "auto" or "socks5" or "http")) throw new ArgumentException("Invalid connection mode");
        if (value.VkTeams && (value.VkAuthorized || !Guid.TryParseExact(value.TeamsProfileId, "D", out var teams) || teams == Guid.Empty)) throw new ArgumentException("Invalid guest profile");
        if (value.VkAuthorized ? !Regex.IsMatch(value.VkAccountScope, "\\A[a-f0-9]{64}\\z") : value.VkAccountScope.Length != 0)
            throw new ArgumentException("Invalid local account scope");
        if (value.Sni.Length > 253 || (value.Sni.Length > 0 && !Regex.IsMatch(value.Sni, "\\A[A-Za-z0-9.-]+\\z"))) throw new ArgumentException("Invalid SNI");
        RuntimeSettings.Validate(value.Options, requireProxyAuthentication: value.Mode != "vpn" && !checkHashes);
        if (!checkHashes && value.Mode != "vpn" && ProxyNetworking.IncludesLan(value.Options.ProxyAccess) &&
            (!value.Options.ProxyAuthentication || value.Options.ProxyInterface.Length == 0 || value.Options.ProxyPassword.Length < 12))
            throw new ArgumentException("LAN proxy requires a network and strong authentication");
        RoutingRules.Validate(value.Routing);
        if (!checkHashes) VpnSharingPolicy.Validate(value);
        TrustedNetworks.Validate(value.TrustedNetworks);
        if (value.ProxyPort == c.LocalPort) throw new ArgumentException("Proxy and transport ports must differ");
    }
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Protocol;
namespace Tarvis.Core.Tests;

public sealed class TeamsModeTests
{
    private static ProfileStore Configured()
    {
        var store = new ProfileStore();
        store.Profiles[0].Connection = new() { Host = "vpn.example.org", Password = "fixture-password" };
        return store;
    }
    [Fact] public void NewProfilesStartWithoutHashesAndLegacyChoiceStillRequiresThem()
    {
        var store = Configured();
        Assert.True(store.Profiles[0].VkTeams);
        Assert.Empty(AutomaticStartupProfile.Problem(store));
        var start = RuntimeSettings.CreateStart(store, 0);
        Assert.True(start.VkTeams); Assert.False(start.VkAuthorized); Assert.Empty(start.VkAccountScope);
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(start, checkHashes: true));
        store.Profiles[0].VkTeams = false;
        Assert.NotEmpty(AutomaticStartupProfile.Problem(store));
    }
    [Fact] public void NewLinkImportsUseGuestModeAndKeepExistingHashesForOtherModes()
    {
        var imported = ProfileEdits.ImportConnection(new(), 1, new() { Host = "vpn.example.org", Password = "fixture-password", Hashes = "synthetic_hash_1234" });
        Assert.True(imported.Profiles[1].VkTeams);
        Assert.Equal("synthetic_hash_1234", imported.Profiles[1].Connection.Hashes);
    }
    [Fact] public void LegacyVaultMigrationPreservesConfiguredModesAndOnlyDefaultsEmptySlots()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var store = Configured(); store.Profiles[0].Connection.Hashes = "synthetic_hash_1234";
            var json = JsonSerializer.SerializeToNode(store)!;
            json.AsObject().Remove("VkModeInitialized");
            foreach (var node in json["Profiles"]!.AsArray()) { node!.AsObject().Remove("VkTeams"); node.AsObject().Remove("TeamsProfileId"); }
            File.WriteAllText(Path.Combine(root, "profiles.dpapi"), json.ToJsonString());
            var repository = new ProfileRepository(root, new FixtureProtection());
            var migrated = repository.Load(); Assert.False(migrated.Profiles[0].VkTeams); Assert.True(migrated.Profiles[1].VkTeams);
            migrated.Profiles[1].VkTeams = false; repository.Save(migrated);
            Assert.False(repository.Load().Profiles[1].VkTeams);
        }
        finally { Directory.Delete(root, true); }
    }
    private sealed class FixtureProtection : IProfileProtection
    { public byte[] Protect(byte[] bytes) => bytes; public byte[] Unprotect(byte[] bytes) => bytes; }
    [Fact] public void FreshInstallationDefaultsGuestAndEachProfileRemembersItsChosenMode()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var repository = new ProfileRepository(root, new FixtureProtection()); var store = repository.Load();
            Assert.All(store.Profiles, p => Assert.True(p.VkTeams));
            store = ProfileEdits.SelectVkMode(store, 2); repository.Save(store);
            store.SelectedSlot = 1; store = ProfileEdits.SelectVkMode(store, 1); repository.Save(store);
            var reopened = repository.Load();
            Assert.False(reopened.Profiles[0].VkTeams); Assert.False(reopened.Profiles[0].VkAuthorized);
            Assert.False(reopened.Profiles[1].VkTeams); Assert.True(reopened.Profiles[1].VkAuthorized);
            Assert.True(reopened.Profiles[2].VkTeams); Assert.False(reopened.Profiles[2].VkAuthorized);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public void ManagedActivationDefaultsGuestAndRedeliveryPreservesChoiceAndSessionScope()
    {
        var delivery = new RemoteDelivery { Kind = "base", Binding = new('b', 32), CapabilityBinding = new('b', 32), CapabilityKey = new('k', 32),
            CapabilityUrl = "https://wdttplus.ru/opaque/access", Connection = new() { Host = "vpn.example.org", Password = "fixture-password" }, MaxWorkers = 18 };
        var store = ManagedProfiles.Apply(new(), 0, delivery);
        Assert.True(store.Profiles[0].VkTeams); Assert.Empty(ConnectionPresentation.Missing(store.Profiles[0]));
        string scope = store.Profiles[0].TeamsProfileId;
        store.Profiles[0].VkTeams = false; store.Profiles[0].Connection.Hashes = "synthetic_hash_1234";
        var returned = ManagedProfiles.Apply(store, 0, delivery);
        Assert.False(returned.Profiles[0].VkTeams); Assert.Equal(scope, returned.Profiles[0].TeamsProfileId);
    }
    [Fact] public void CopyAndClearDoNotReuseGuestIdentityOrLoseFastCallsPreference()
    {
        var store = Configured(); store.Profiles[0].Options.VkCallsPreflight = true;
        var copied = ProfileEdits.Copy(store, 0, 1);
        Assert.True(copied.Profiles[1].VkTeams); Assert.NotEqual(store.Profiles[0].TeamsProfileId, copied.Profiles[1].TeamsProfileId);
        var cleared = ProfileEdits.Clear(store, 0);
        Assert.True(cleared.Profiles[0].VkTeams); Assert.NotEqual(store.Profiles[0].TeamsProfileId, cleared.Profiles[0].TeamsProfileId);
        Assert.False(cleared.Profiles[0].VkAccountNoticeShown);
        var draft = ProfileEdits.Clone(store).Profiles[0]; draft.Managed = true; store.Profiles[0].Managed = true;
        draft.VkAuthorized = true; draft.VkAccountId = Guid.NewGuid().ToString("D");
        Assert.True(ProfileEdits.ReplaceManagedLocal(store, draft).Profiles[0].Options.VkCallsPreflight);
    }
    [Fact] public void GuestStartupUsesStdinSecretsAndDisablesOnlyEffectiveLegacyFastCalls()
    {
        var request = RuntimeSettings.CreateStart(Configured(), 0);
        request.Connection.Hashes = "synthetic_hash_1234";
        var secret = new TeamsStartup(Path.Combine(Path.GetTempPath(), "guest.state"), new('k', 43), false);
        var args = TransportStart.Arguments(request, 5, 0, "1.1.1.1");
        Assert.Contains("-vk-teams=true", args); Assert.Contains("-vkcalls-preflight=false", args);
        Assert.DoesNotContain(secret.Key, string.Join(" ", args)); Assert.DoesNotContain(secret.Store, string.Join(" ", args));
        string line = TransportStart.StartupLine(request, teams: secret);
        string encoded = line.Split('|')[1].Replace('-', '+').Replace('_', '/');
        using var json = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        Assert.Equal("", json.RootElement.GetProperty("vk_hashes").GetString());
        Assert.Equal(secret.Key, json.RootElement.GetProperty("teams_key").GetString());
        Assert.False(json.RootElement.GetProperty("teams_retry_pending").GetBoolean());
        Assert.Throws<ArgumentException>(() => TransportStart.StartupLine(request));
    }
    [Theory]
    [InlineData("TEAMS_RETRY|HTTP_429|call|1", true)]
    [InlineData("TEAMS_ERROR|RETRY_REQUIRED|guest|0", false)]
    [InlineData("TEAMS_ERROR|API_401|login", false)]
    public void TypedGuestFailuresAreBoundedAndDoNotBecomeTransportStopEvents(string line, bool retry)
    {
        var request = RuntimeSettings.CreateStart(Configured(), 0);
        Assert.Equal(retry, TeamsDiagnostics.Parse(line)!.Retrying);
        Assert.Equal("teams_issue", RuntimeEvents.Parse(line, request, false)!.Kind);
        request.VkTeams = false; Assert.Null(RuntimeEvents.Parse(line, request, false));
    }
    [Fact] public void GuestModeIgnoresLegacyAccountAndCaptchaFrames()
    {
        var start = RuntimeSettings.CreateStart(Configured(), 0);
        Assert.Null(RuntimeEvents.Parse("VK_ACCOUNT_V1|ANON_BLOCKED", start, false));
        Assert.Null(RuntimeEvents.Parse("USER_INTERACTION_REQUIRED_V1|captcha", start, false));
        var state = new ServiceSnapshot("error", 0, 3, "vpn", "Ethernet", [new LogEntry(1, "warning", "old", 1) { Code = "vk_account_ANON_BLOCKED" }], VkTeams: true);
        Assert.Empty(VkConnectionIssue.FromSnapshot(state));
        var issue = new TeamsIssue(0, "guest", "LIMIT", true);
        Assert.Null(TeamsDiagnostics.Current(state with { State = "disconnected", TeamsIssues = [issue] }));
    }
    [Fact] public void JournalAndDiagnosticExportRetainBoundedGuestCodesAndGroups()
    {
        var history = new JournalHistory();
        var entry = new LogEntry(1, "warning", "ВК Teams: временный отказ", 1, 0) { Code = "vk_teams_HTTP_429" };
        history.Observe(Guid.NewGuid(), [entry]);
        Assert.Equal("vk_teams_HTTP_429", history.All()[0].Code);
        Assert.False(FailureDiagnostics.KnownCode("vk_teams_secret_token"));
        var state = new ServiceSnapshot("vpn_ready", 0, 3, "vpn", "Ethernet", [], VkTeams: true,
            TeamsIssues: [new(0, "guest", "LIMIT", true), new(1, "call", "API_102", false)]);
        string report = DiagnosticReport.Build(state, null);
        Assert.Contains("LIMIT", report); Assert.Contains("API_102", report); Assert.Contains("группа 2", report);
    }
    [Theory]
    [InlineData("TEAMS_ERROR|secret_token|call|0")]
    [InlineData("TEAMS_ERROR|NETWORK|unknown|0")]
    [InlineData("TEAMS_ERROR|NETWORK|call|16")]
    [InlineData("TEAMS_ERROR|NETWORK|call|0|https://private")]
    public void UnknownFramesDoNotLeakProviderData(string line) => Assert.Null(TeamsDiagnostics.Parse(line));
    [Fact] public void ReadyOnlyAcknowledgesItsOwnGroupAndNotificationsPointToModeSettings()
    {
        Assert.Equal(2, TeamsDiagnostics.Ready("TEAMS_READY|2")); Assert.Null(TeamsDiagnostics.Ready("TEAMS_READY|16"));
        var issue = new TeamsIssue(1, "call", "HTTP_429", true);
        var state = new ServiceSnapshot("vpn_ready", 0, 2, "vpn", "Ethernet", [], VkTeams: true, TeamsIssues: [issue]);
        var notices = new ConnectionNoticeState();
        var notice = notices.Update(state)!; Assert.Equal("warning", notice.Level);
        Assert.Contains("Работающие каналы сохраняются", notice.Text);
        Assert.Equal("vkMode", ConnectionCorrections.Runtime(notice.Code, state, null, false).Field);
        Assert.True(ConnectionPresentation.CanStopRuntime(state));
        Assert.Empty(notices.Update(state with { TeamsIssues = [] })!.Text);
        Assert.Contains("Без аккаунта", DiagnosticReport.Build(state, null));
    }
}

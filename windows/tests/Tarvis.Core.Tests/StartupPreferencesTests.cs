using System.Text;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class StartupPreferencesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-startup-" + Guid.NewGuid().ToString("N"));
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(x => (byte)(x ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private string FilePath => Path.Combine(root, "startup.dat");
    private StartupPreferencesStore Store => new(FilePath, new Protection());
    private static ProfileStore Profiles()
    {
        var store = new ProfileStore();
        foreach (var p in store.Profiles)
        { p.Connection.Host = "vpn.example.org"; p.Connection.Password = "synthetic-password"; p.Connection.Hashes = new string('a', 43); }
        store.SelectedSlot = 2; return store;
    }
    [Fact]
    public void NewPreferencesRestorePreviousConnectionWhileLegacyEnabledRegistrationKeepsItsBehavior()
    {
        Assert.Equal(StartupConnectionMode.Restore, Store.Load().Mode);
        Assert.Equal(StartupConnectionMode.Always, Store.Load(legacyEnabled: true).Mode);
        Store.Save(new() { Mode = StartupConnectionMode.Restore });
        Assert.Equal(StartupConnectionMode.Restore, Store.Load(legacyEnabled: true).Mode);
    }
    [Fact]
    public void OldInactiveDefaultMigratesOnceButExplicitTrayOnlyAndActiveLegacyChoiceRemain()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(FilePath, new Protection().Protect("{\"Mode\":0}"u8.ToArray()));
        Assert.Equal(StartupConnectionMode.Restore, Store.Load().Mode);
        Assert.Equal(StartupConnectionMode.None, Store.Load(legacyEnabled: true).Mode);
        Store.Save(new() { Mode = StartupConnectionMode.None, ModeSelected = true });
        Assert.Equal(StartupConnectionMode.None, Store.Load().Mode);
        Assert.True(Store.Load().ModeSelected);
    }
    [Fact]
    public void FixedSelectedAndRestoredTargetsAreIndependentAndNeverFallBackToAnotherProfile()
    {
        var store = Profiles();
        Assert.Null(new StartupPreferences().Target(store));
        Assert.Equal(2, new StartupPreferences { Mode = StartupConnectionMode.Always }.Target(store));
        Assert.Equal(1, new StartupPreferences { Mode = StartupConnectionMode.Always, ProfileSlot = 1 }.Target(store));
        Assert.Null(new StartupPreferences { Mode = StartupConnectionMode.Restore }.Target(store));
        var receipt = new StartupResume(0, AutomaticStartupProfile.Identity(StartupPreferences.AtSlot(store, 0)), 1);
        var restore = new StartupPreferences { Mode = StartupConnectionMode.Restore, Resume = receipt };
        Assert.Equal(0, restore.Target(store)); Assert.True(restore.MatchesResume(store, 0));
        store.Profiles[0].Connection.Host = "replacement.example.org";
        Assert.False(restore.MatchesResume(store, 0)); Assert.False(restore.MatchesResume(store, 2));
    }
    [Fact]
    public void ProtectedSettingsRoundTripAndConsumedReceiptStaysConsumedAcrossRestart()
    {
        var value = new StartupPreferences { Mode = StartupConnectionMode.Restore, ProfileSlot = 1,
            Resume = new(0, new string('a', 64), 123) };
        Store.Save(value); Assert.Equal(value, Store.Load());
        Assert.DoesNotContain("Identity", Encoding.UTF8.GetString(File.ReadAllBytes(FilePath)));
        Store.Save(Store.Load() with { Resume = null }); Assert.Null(Store.Load().Resume);
        Assert.Equal(StartupConnectionMode.Restore, Store.Load().Mode);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }
    [Fact]
    public void CorruptOrInvalidSettingsNeverReplaceTheLastSavedPreference()
    {
        Store.Save(new() { Mode = StartupConnectionMode.Always, ProfileSlot = 1 });
        byte[] before = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidDataException>(() => Store.Save(new() { Mode = (StartupConnectionMode)42 }));
        Assert.Throws<InvalidDataException>(() => Store.Save(new() { ProfileSlot = 3 }));
        Assert.Throws<InvalidDataException>(() => Store.Save(new() { Resume = new(0, "invalid", 1) }));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        File.WriteAllBytes(FilePath, new Protection().Protect("{\"Mode\":42}"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => Store.Load());
    }
    [Fact]
    public void CancelledShutdownInstallerCloseAndManualCancellationDoNotProduceAResume()
    {
        var state = new StartupSessionEnd(); var receipt = new StartupResume(1, new string('a', 64), 123);
        state.Query(receipt, applicationOnly: false); Assert.True(state.Pending);
        Assert.False(state.End(false, false).Commit); Assert.False(state.Pending);
        state.Query(receipt, applicationOnly: true); Assert.False(state.End(true, true).Commit);
        state.Query(receipt, applicationOnly: false); state.Query(null, applicationOnly: true);
        Assert.False(state.End(true, false).Commit);
        state.Query(receipt, applicationOnly: false);
        Assert.Equal((true, receipt), state.End(true, false));
        Assert.False(state.End(true, false).Commit);
        state.Query(null, applicationOnly: false);
        Assert.Equal((true, (StartupResume?)null), state.End(true, false));
    }
    [Fact]
    public void RestorationRemembersTheRunningProfileAndDoesNotAdoptLaterEditsOrAnotherGeneration()
    {
        var history = new StartupConnectionHistory(); var receipt = new StartupResume(1, new string('a', 64), 123);
        var current = new ServiceSnapshot("proxy_ready", 1, 5, "auto", "Ethernet", [], InstanceId: Guid.NewGuid());
        int captures = 0;
        StartupResume Capture(int slot) { Assert.Equal(1, slot); captures++; return receipt; }
        history.Observe(current, Capture); history.Observe(current, Capture);
        Assert.Equal(1, captures); Assert.Equal(receipt, history.Resume);
        history.Observe(current with { State = "waiting_network" }, Capture); Assert.Equal(receipt, history.Resume);
        history.Observe(current with { State = "connecting", Generation = 6 }, Capture); Assert.Null(history.Resume);
        history.Observe(current, Capture);
        history.Observe(current with { State = "disconnected" }, Capture); Assert.Null(history.Resume);
        history.Observe(current, Capture); history.Clear(); Assert.Null(history.Resume);
    }
    [Fact]
    public void RedirectedPreferenceFileCannotReadOrOverwriteAnUnrelatedFile()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(root); string target = Path.Combine(root, "unrelated"); File.WriteAllText(target, "preserve");
        File.CreateSymbolicLink(FilePath, target);
        Assert.Throws<IOException>(() => Store.Load()); Assert.Throws<IOException>(() => Store.Save(new()));
        Assert.Equal("preserve", File.ReadAllText(target));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

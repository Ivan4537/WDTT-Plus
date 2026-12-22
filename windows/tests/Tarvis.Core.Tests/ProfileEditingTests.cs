using System.Security.Cryptography;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ProfileEditingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wdtt-vault-tests-" + Guid.NewGuid().ToString("N"));
    // Test-only reversible protection: production always supplies CurrentUser DPAPI.
    private sealed class Protection : IProfileProtection
    {
        public bool Fail { get; set; }
        public byte[]? LastPlain { get; private set; }
        public byte[] Protect(byte[] plain) { LastPlain = plain; if (Fail) throw new CryptographicException(); return plain.Select(x => (byte)(x ^ 0xa5)).ToArray(); }
        public byte[] Unprotect(byte[] bytes) { LastPlain = bytes.Select(x => (byte)(x ^ 0xa5)).ToArray(); return LastPlain; }
    }
    private static ConnectionSettings Connection() => new() { Host = "203.0.113.17", Password = "example-password", Hashes = "hash_one", Name = "Тест", MaxWorkers = 18 };
    [Fact]
    public void FirstLoadPersistsStableIdentityAndSelectionSurvivesReload()
    {
        var protection = new Protection(); var repo = new ProfileRepository(directory, protection);
        var first = repo.Load(); var second = new ProfileRepository(directory, protection).Load();
        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.All(first.Profiles, profile => Assert.Equal("vpn", profile.Mode));
        Assert.All(second.Profiles, profile => Assert.Equal("vpn", profile.Mode));
        first.SelectedSlot = 2; repo.Save(first);
        var saved = repo.Load(); Assert.Equal(2, saved.SelectedSlot); Assert.Equal(1, saved.StorageRevision);
        Assert.All(protection.LastPlain!, x => Assert.Equal(0, x));
    }
    [Fact]
    public void StaleWriterCannotReplaceNewerProfilesOrIdentity()
    {
        var repo = new ProfileRepository(directory, new Protection());
        var original = repo.Load(); var stale = repo.Load();
        var edited = ProfileEdits.ImportConnection(original, 1, Connection()); repo.Save(edited);
        stale.SelectedSlot = 2; Assert.Throws<ProfileConflictException>(() => repo.Save(stale));
        var otherIdentity = repo.Load(); otherIdentity.DeviceId = Guid.NewGuid().ToString("D");
        Assert.Throws<ProfileConflictException>(() => repo.Save(otherIdentity));
        Assert.Equal("example-password", repo.Load().Profiles[1].Connection.Password);
        Assert.Equal(0, stale.StorageRevision);
    }
    [Fact]
    public void FailedProtectionLeavesExistingVaultAndCallerRevisionUntouched()
    {
        var protection = new Protection(); var repo = new ProfileRepository(directory, protection); var original = repo.Load();
        byte[] before = File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"));
        var edited = ProfileEdits.ImportConnection(original, 0, Connection()); protection.Fail = true;
        Assert.Throws<CryptographicException>(() => repo.Save(edited));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi")));
        Assert.Equal(0, edited.StorageRevision); Assert.Empty(original.Profiles[0].Connection.Host);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp")); Assert.All(protection.LastPlain!, x => Assert.Equal(0, x));
    }
    [Fact]
    public void CorruptionNeverCreatesAReplacementIdentityOrEmptyVault()
    {
        Directory.CreateDirectory(directory); var path = Path.Combine(directory, "profiles.dpapi");
        byte[] invalid = [1, 2, 3]; File.WriteAllBytes(path, invalid);
        Assert.ThrowsAny<Exception>(() => new ProfileRepository(directory, new Protection()).Load());
        Assert.Equal(invalid, File.ReadAllBytes(path));
    }
    [Fact]
    public void OlderStoreWithoutRevisionKeepsItsIdentity()
    {
        Directory.CreateDirectory(directory); var protection = new Protection(); var original = new ProfileStore();
        string json = JsonSerializer.Serialize(original).Replace("\"StorageRevision\":0,", "");
        File.WriteAllBytes(Path.Combine(directory, "profiles.dpapi"), protection.Protect(System.Text.Encoding.UTF8.GetBytes(json)));
        var repo = new ProfileRepository(directory, protection); var loaded = repo.Load(); repo.Save(loaded);
        Assert.Equal(original.DeviceId, repo.Load().DeviceId); Assert.Equal(2, loaded.StorageRevision);
    }
    [Theory]
    [InlineData("auto")]
    [InlineData("socks5")]
    [InlineData("http")]
    public void ExistingUnusedSlotsAdoptVpnOnceWithoutChangingConfiguredProxy(string mode)
    {
        Directory.CreateDirectory(directory); var protection = new Protection(); var original = new ProfileStore();
        original.Profiles[0].Mode = original.Profiles[1].Mode = original.Profiles[2].Mode = mode;
        original.Profiles[1].Connection = Connection();
        original.Profiles[2].Name = "Позже"; original.Profiles[2].Sni = "example.invalid";
        File.WriteAllBytes(Path.Combine(directory, "profiles.dpapi"), protection.Protect(JsonSerializer.SerializeToUtf8Bytes(original)));
        var repo = new ProfileRepository(directory, protection); var loaded = repo.Load();
        Assert.Equal(original.DeviceId, loaded.DeviceId); Assert.Equal(1, loaded.StorageRevision);
        Assert.True(loaded.DefaultModeInitialized);
        Assert.Equal("vpn", loaded.Profiles[0].Mode); Assert.Equal("vpn", loaded.Profiles[2].Mode);
        Assert.Equal(mode, loaded.Profiles[1].Mode);
        Assert.Equal("example-password", loaded.Profiles[1].Connection.Password);
        Assert.Equal("Позже", loaded.Profiles[2].Name); Assert.Equal("example.invalid", loaded.Profiles[2].Sni);
        Assert.Throws<ProfileConflictException>(() => repo.Save(original));
        loaded.Profiles[0].Mode = mode; repo.Save(loaded);
        var reloaded = repo.Load();
        Assert.Equal(mode, reloaded.Profiles[0].Mode); Assert.Equal(mode, reloaded.Profiles[1].Mode);
        Assert.Equal(2, reloaded.StorageRevision);
    }
    [Fact]
    public void FailedDefaultInitializationLeavesPreviousVaultUntouched()
    {
        Directory.CreateDirectory(directory); var protection = new Protection(); var original = new ProfileStore();
        original.Profiles[2].Mode = "auto";
        string path = Path.Combine(directory, "profiles.dpapi");
        byte[] before = protection.Protect(JsonSerializer.SerializeToUtf8Bytes(original)); File.WriteAllBytes(path, before);
        protection.Fail = true;
        Assert.Throws<CryptographicException>(() => new ProfileRepository(directory, protection).Load());
        Assert.Equal(before, File.ReadAllBytes(path)); Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        protection.Fail = false;
        var loaded = new ProfileRepository(directory, protection).Load();
        Assert.Equal("vpn", loaded.Profiles[2].Mode); Assert.Equal(original.DeviceId, loaded.DeviceId);
    }
    [Fact]
    public void MissingIdentityCannotSilentlyGenerateANewInstallation()
    {
        Directory.CreateDirectory(directory); var protection = new Protection();
        byte[] incomplete = protection.Protect("{}"u8.ToArray());
        string path = Path.Combine(directory, "profiles.dpapi"); File.WriteAllBytes(path, incomplete);
        Assert.Throws<JsonException>(() => new ProfileRepository(directory, protection).Load());
        Assert.Equal(incomplete, File.ReadAllBytes(path));
    }
    [Fact]
    public void LockedVaultAndOversizedPayloadFailWithoutReplacement()
    {
        var repo = new ProfileRepository(directory, new Protection()); var first = repo.Load();
        using (var lease = new FileStream(Path.Combine(directory, "profiles.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => repo.Save(first));
        string path = Path.Combine(directory, "profiles.dpapi");
        File.WriteAllBytes(path, new byte[256 * 1024 + 1]);
        Assert.Throws<InvalidDataException>(() => repo.Load()); Assert.Equal(256 * 1024 + 1, new FileInfo(path).Length);
    }
    [Fact]
    public void ImportIsDetachedAndResetsOldLocalTransportOptions()
    {
        var original = new ProfileStore(); original.Profiles[1].StreamOnly = true; original.Profiles[1].Sni = "old.example";
        var input = Connection(); var candidate = ProfileEdits.ImportConnection(original, 1, input);
        input.Password = "changed-after-preview";
        Assert.Empty(original.Profiles[1].Connection.Password); Assert.Equal("example-password", candidate.Profiles[1].Connection.Password);
        Assert.False(candidate.Profiles[1].StreamOnly); Assert.Empty(candidate.Profiles[1].Sni);
        Assert.Equal(original.DeviceId, candidate.DeviceId); Assert.Equal(9, candidate.Profiles[1].Workers);
        Assert.Equal("vpn", candidate.Profiles[1].Mode);
    }
    [Theory]
    [InlineData("auto")]
    [InlineData("socks5")]
    [InlineData("http")]
    public void SavedProxyModeSurvivesReloadAndUnrelatedProfileChanges(string mode)
    {
        var repo = new ProfileRepository(directory, new Protection());
        var store = repo.Load(); store.Profiles[0].Mode = mode; repo.Save(store);
        var loaded = new ProfileRepository(directory, new Protection()).Load();
        Assert.Equal(mode, loaded.Profiles[0].Mode);
        var imported = ProfileEdits.ImportConnection(loaded, 1, Connection()); repo.Save(imported);
        Assert.Equal(mode, repo.Load().Profiles[0].Mode);
        var cleared = ProfileEdits.Clear(repo.Load(), 1); repo.Save(cleared);
        var saved = repo.Load();
        Assert.Equal("vpn", saved.Profiles[1].Mode);
        Assert.Equal(mode, saved.Profiles[0].Mode);
    }
    [Fact]
    public void InvalidEditAndManagedImportOrExportNeverMutateOriginal()
    {
        var original = new ProfileStore(); var invalid = Connection(); invalid.Hashes = "a,b,c,d,e";
        Assert.Throws<ProfileEditException>(() => ProfileEdits.ImportConnection(original, 0, invalid));
        Assert.Empty(original.Profiles[0].Connection.Hashes);
        original.Profiles[0].Managed = true; original.Profiles[0].CapabilityKey = "private-test-capability";
        Assert.Throws<ProfileEditException>(() => ProfileEdits.ImportConnection(original, 0, Connection()));
        Assert.Throws<ProfileEditException>(() => ProfileEdits.ExportConnection(original, 0));
        Assert.Equal("private-test-capability", original.Profiles[0].CapabilityKey);
    }
    [Fact]
    public void ExportContainsOnlyOrdinaryConnectionFieldsAndRoundTrips()
    {
        var current = ProfileEdits.ImportConnection(new(), 2, Connection());
        current.Profiles[2].CapabilityKey = "unused-private-test"; current.Profiles[2].Binding = "unused-binding";
        string link = ProfileEdits.ExportConnection(current, 2);
        Assert.DoesNotContain("unused", link); Assert.DoesNotContain(current.DeviceId, link);
        var parsed = ConnectionLink.Parse(link); Assert.Equal("example-password", parsed.Password); Assert.Equal(18, parsed.MaxWorkers); Assert.Equal("Тест", parsed.Name);
    }
    [Theory]
    [InlineData("@Иван_1-# [дом] * + `тест` \\")]
    [InlineData("name&password=other#?")]
    public void NamedClientLinkPreservesImportedProfileAndStoredName(string name)
    {
        var source = Connection(); source.Name = name;
        var repository = new ProfileRepository(directory, new Protection());
        var imported = ProfileEdits.ImportConnection(repository.Load(), 1, ConnectionLink.Parse(ConnectionLink.Build(source)));
        Assert.Equal(name, imported.Profiles[1].Name);
        Assert.Equal(name, imported.Profiles[1].DisplayName);
        repository.Save(imported);
        Assert.Equal(name, repository.Load().Profiles[1].Name);
        Assert.Equal(name, ConnectionLink.Parse(ProfileEdits.ExportConnection(repository.Load(), 1)).Name);
    }

    [Fact]
    public void ExportRejectsPasswordThatAndroidWouldSilentlyTrim()
    {
        var connection = Connection(); connection.Password = " leading-and-trailing ";
        var current = ProfileEdits.ImportConnection(new(), 0, connection);
        Assert.Throws<ProfileEditException>(() => ProfileEdits.ExportConnection(current, 0));
        Assert.Equal(" leading-and-trailing ", current.Profiles[0].Connection.Password);
    }
    [Fact]
    public void AdminSubsetUsesAndroidPortRulesAndIgnoresSecretsOutsideConnection()
    {
        const string document = """
            {"format":"wdtt-plus-admin-settings","version":1,"profiles":[
              {"peer":"203.0.113.17:56009","connectionPassword":"test-password","vkHashes":"test_hash","profileName":"Дом","manualPortsEnabled":false,"serverWgPort":99,"listenPort":22,"secondaryVkHash":"fallback_hash","deployPassword":"ssh-private","mainPassword":"owner-private","workersPerHash":108,"profileMaxWorkers":18},
              {"omitted":true},{}]}
            """;
        var imported = Assert.Single(AdminConnectionImport.Read(document));
        Assert.Equal(0, imported.SourceSlot); Assert.Equal(56009, imported.Connection.DtlsPort);
        Assert.Equal(56001, imported.Connection.WgPort); Assert.Equal(9000, imported.Connection.LocalPort);
        Assert.Equal("test_hash", imported.Connection.Hashes); Assert.Equal(18, imported.Connection.MaxWorkers);
        string link = ConnectionLink.Build(imported.Connection);
        Assert.DoesNotContain("private", link); Assert.DoesNotContain("fallback", link);
    }
    [Theory]
    [InlineData("{\"format\":\"wdtt-plus-admin-settings\",\"version\":2,\"profiles\":[{},{},{}]}")]
    [InlineData("{\"format\":\"wdtt-plus-admin-settings\",\"version\":1,\"profiles\":[{}]}")]
    [InlineData("{\"format\":\"wdtt-server-backup\",\"version\":1,\"profiles\":[{},{},{}]}")]
    public void AdminSubsetRejectsWrongSchema(string document) => Assert.Throws<FormatException>(() => AdminConnectionImport.Read(document));
    [Fact]
    public void AdminLinkModeHonorsTheLinkInsteadOfStaleManualFields()
    {
        string link = ConnectionLink.Build(Connection());
        string document = JsonSerializer.Serialize(new { format = "wdtt-plus-admin-settings", version = 1,
            profiles = new object[] { new { wdttLinkMode = true, wdttLink = link, peer = "invalid-manual", connectionPassword = "old-password", profileMaxWorkers = 9 }, new { }, new { omitted = true } } });
        var item = Assert.Single(AdminConnectionImport.Read(document));
        Assert.Equal("203.0.113.17", item.Connection.Host); Assert.Equal("example-password", item.Connection.Password); Assert.Equal(9, item.Connection.MaxWorkers);
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
}

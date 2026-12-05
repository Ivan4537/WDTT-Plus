using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ImportDocumentTests
{
    [Fact]
    public void EncryptedServerCopyIsPreparedForRestoreWithoutExposingItsContent()
    {
        var snapshot = AdminReply.Parse(AdminMaintenanceTests.ExportResponse(AdminMaintenanceTests.Snapshot()),
            AdminOperation.StoredBackup("backup-export", AdminMaintenanceTests.Id), "owner").Snapshot!;
        string content = snapshot.Encrypt("vpn.example.org", "fixture-password");
        var document = ImportDocument.Parse(content);
        Assert.Equal(ImportDestination.ServerRestore, document.Destination);
        Assert.Equal("Резервные копии", document.Section); Assert.Equal(content, document.Content);
        Assert.DoesNotContain(content, document.ToString()); Assert.DoesNotContain("synthetic-owner", document.Description);
        Assert.Equal("Восстановить сервер из файла", document.Action);
    }
    [Theory]
    [InlineData("{\"format\":\"wdtt-server-backup\",\"version\":4}")]
    [InlineData("{\"format\":\"wdtt-plus-admin-settings\",\"version\":1}")]
    public void PlainServerDocumentsCannotEnterRestore(string content)
    {
        var document = ImportDocument.Parse(content);
        Assert.Equal(ImportDestination.ProtectedFileRequired, document.Destination);
        Assert.Equal("Импорт и экспорт", document.Section);
    }
    [Fact]
    public void ConnectionAndClientRemainSeparateFromServerRestore()
    {
        string connection = ConnectionLink.Build(new() { Host = "vpn.example.org", Password = "fixture-password", Hashes = "fixture_hash" });
        var profile = ImportDocument.Parse(connection);
        Assert.Equal(ImportDestination.Connection, profile.Destination);
        string client = TransferDocuments.EncodeClient(new() { Password = AdminTests.ClientPassword });
        Assert.Equal(ImportDestination.Client, ImportDocument.Parse(client).Destination);
    }
    [Theory]
    [InlineData("https://wdttplus.ru/c/abcdef")]
    [InlineData("wdtt://return?document=https%3A%2F%2Fwdttplus.ru%2Fc%2Fabcdef")]
    public void ExternalManagedLinkOnlyPreparesTheValidatedDocument(string link)
    {
        var request = ImportDocument.Parse(link);
        Assert.Equal(ImportDestination.ManagedProfile, request.Destination);
        Assert.Equal("https://wdttplus.ru/c/abcdef", request.Content);
        Assert.Equal("Импорт и экспорт", request.Section);
    }
    [Theory]
    [InlineData("https://foreign.example/c/abcdef")][InlineData("file:///etc/passwd")]
    [InlineData("{\"format\":\"unknown\",\"version\":1}")]
    public void UnsupportedExternalInputCannotBecomeAnImport(string input) => Assert.ThrowsAny<Exception>(() => ImportDocument.Parse(input));
    [Fact]
    public void RestoreTargetListIncludesNewServersAndExcludesManagedProfiles()
    {
        var profiles = new ProfileStore(); profiles.Profiles[0].Server = AdminTests.Access(); profiles.Profiles[1].Managed = true;
        var choices = ServerImportTarget.Choices(profiles);
        Assert.Equal(new[] { 0, 2 }, choices.Select(x => x.Slot));
        Assert.True(choices[0].HasAccess); Assert.False(choices[1].HasAccess);
        Assert.Contains("127.0.0.1", choices[0].Label);
        Assert.All(choices, x => { Assert.DoesNotContain("ssh-test-value", x.ToString()); Assert.DoesNotContain("owner-test-value", x.ToString()); });
        Assert.Equal(0, profiles.SelectedSlot); Assert.Null(profiles.Profiles[2].Server);
    }
    [Fact]
    public void NoManagedProfileCanBeOfferedAsAnEmptyRestoreTarget()
    {
        var profiles = new ProfileStore(); foreach (var profile in profiles.Profiles) profile.Managed = true;
        Assert.Empty(ServerImportTarget.Choices(profiles));
        profiles.Profiles[0].Slot = 2;
        Assert.Throws<InvalidDataException>(() => ServerImportTarget.Choices(profiles));
    }
}

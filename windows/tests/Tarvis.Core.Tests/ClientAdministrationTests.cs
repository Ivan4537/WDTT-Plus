using System.Text;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ClientAdministrationTests
{
    [Fact]
    public void CreateCarriesOptionalSettingsInOneExistingServerCommand()
    {
        var limits = ClientAdministration.ParseLimits("1,5", "12.5", "2");
        var operation = AdminOperation.Create("Laptop", 30, "56000,56001,9000", "fixture_hash", "ABCDEFGHJKLMNPQR", limits, true);
        Assert.Equal("create", operation.Name); Assert.True(operation.Mutating);
        string Value(string flag) => operation.Arguments[operation.Arguments.ToList().IndexOf(flag) + 1];
        Assert.Equal("1500000000", Value("--quota-bytes")); Assert.Equal("12500", Value("--download-kbps"));
        Assert.Equal("2000", Value("--upload-kbps")); Assert.Equal("fixture_hash", Value("--vk-hash"));
        Assert.Equal("ABCDEFGHJKLMNPQR", Value("--client-password"));
        Assert.Throws<ArgumentException>(() => AdminOperation.Create("Laptop", 30, limits: limits));
    }
    [Theory]
    [InlineData("-1", "0", "0")][InlineData("NaN", "0", "0")][InlineData("0.0000000001", "0", "0")]
    [InlineData("0", "10000.001", "0")][InlineData("1000000.1", "0", "0")][InlineData("0", "0", "1e3")]
    public void InvalidLimitsCannotBeRoundedOrSent(string quota, string down, string up) =>
        Assert.Throws<ProfileEditException>(() => ClientAdministration.ParseLimits(quota, down, up));
    [Fact]
    public void SwitchingQuotaModeValidatesVisibleFieldsAndPreservesStoredInactiveLimits()
    {
        var previous = new ClientLimits { QuotaBytes = 5_000_000_000, DownloadQuotaBytes = 3_000_000_000, UploadQuotaBytes = 2_000_000_000 };
        var split = ClientAdministration.ParseLimits("bad", "0", "0", true, "4", "1,5", previous);
        Assert.Equal(5_000_000_000, split.QuotaBytes);
        Assert.Equal(4_000_000_000, split.DownloadQuotaBytes);
        Assert.Equal(1_500_000_000, split.UploadQuotaBytes);
        var total = ClientAdministration.ParseLimits("6", "0", "0", false, "bad", "-1", previous);
        Assert.Equal(6_000_000_000, total.QuotaBytes);
        Assert.Equal(previous.DownloadQuotaBytes, total.DownloadQuotaBytes);
        Assert.Equal(previous.UploadQuotaBytes, total.UploadQuotaBytes);
        Assert.Throws<ProfileEditException>(() => ClientAdministration.ParseLimits("5", "0", "0", true, "bad", "2", previous));
    }
    [Fact]
    public void QuotaAndItsUsageUseTheSameDecimalGigabytes()
    {
        string amount = ClientAdministration.QuotaAmount(1_500_000_000);
        Assert.Equal(ClientAdministration.Amount(1_500_000_000, 1_000_000_000) + " ГБ", amount);
        Assert.Contains(amount, ClientAdministration.DescribeLimits(new() { QuotaBytes = 5_000_000_000, UsedBytes = 1_500_000_000 }));
        Assert.Contains(amount, ClientAdministration.DescribeLimits(new() { QuotaMode = "split", DownloadUsedBytes = 1_500_000_000, UsedBytes = 1_500_000_000 }));
    }
    [Fact]
    public void LimitsEditUsesCompareAndSetAndPreservesUsageUnlessExplicitReset()
    {
        var client = new AdminClientInfo { Password = "ABCDEFGHJKLMNPQR", LimitsSupported = true, LimitsRevision = 27 };
        var limits = new ClientLimits { QuotaBytes = 2000, UsedBytes = 1234 };
        var edit = AdminOperation.SetClientLimits(client, limits, false);
        Assert.Contains("--expected-revision", edit.Arguments); Assert.Contains("27", edit.Arguments);
        Assert.DoesNotContain("--reset-quota", edit.Arguments); Assert.DoesNotContain("--quota-used-bytes", edit.Arguments);
        Assert.Contains("--reset-quota", AdminOperation.SetClientLimits(client, limits, true).Arguments);
    }
    [Fact]
    public void AndroidV2TransferRetainsUsageHoldAndRatesAndRequiresCapableTarget()
    {
        const string input = """{"format":"wdtt-plus-client","version":2,"password":"ABCDEFGHJKLMNPQR","label":"Android","vk_hash":"fixture_hash","expires_at":0,"created_at":1,"deactivated":true,"limits":{"quota_bytes":1000000000,"download_kbps":12500,"upload_kbps":2000,"used_bytes":123456,"quota_held":true}}""";
        var value = TransferDocuments.DecodeClient(input);
        Assert.Equal(TransferKind.Client, TransferDocuments.Identify(input));
        var again = TransferDocuments.DecodeClient(TransferDocuments.EncodeClient(value)); Assert.Equal(value.Limits, again.Limits);
        var op = AdminOperation.Import(again, "56000,56001,9000", true);
        Assert.Contains("--quota-hold", op.Arguments); Assert.Contains("123456", op.Arguments); Assert.Contains("--deactivated", op.Arguments);
        Assert.Throws<ArgumentException>(() => AdminOperation.Import(again, "56000,56001,9000"));
        Assert.Throws<FormatException>(() => TransferDocuments.DecodeClient(input.Replace("\"used_bytes\":123456", "\"used_bytes\":-1")));
        Assert.Throws<FormatException>(() => TransferDocuments.DecodeClient(input.Replace("\"limits\":{", "\"missing_limits\":{")));
    }
    [Fact]
    public void PasswordGenerationMatchesServerAndNeverAcceptsOwnerOrExisting()
    {
        foreach (int _ in Enumerable.Range(0, 50)) ClientAdministration.ValidatePassword(ClientAdministration.GeneratePassword(), "owner", []);
        Assert.Throws<ProfileEditException>(() => ClientAdministration.ValidatePassword("ABCDEFGHJKLMNPQR", "ABCDEFGHJKLMNPQR", []));
        Assert.Throws<ProfileEditException>(() => ClientAdministration.ValidatePassword("ABCDEFGHJKLMNPQR", "owner", ["ABCDEFGHJKLMNPQR"]));
    }
    [Fact]
    public void ServerLimitsMustHaveRevisionAndCompleteTransferSurvivesDetailsExport()
    {
        const string json = """{"ok":true,"server":{"client_limits_version":1},"password":{"password":"ABCDEFGHJKLMNPQR","label":"Test","vk_hash":"fixture_hash","ports":"56000,56001,9000","status":"active","limits":{"revision":17,"quota_bytes":5000,"used_bytes":2000,"download_kbps":100,"quota_held":true}}}""";
        var op = AdminOperation.Client("details", "ABCDEFGHJKLMNPQR");
        var reply = AdminReply.Parse(Encoding.UTF8.GetBytes(json), op, "owner");
        Assert.True(reply.Client!.LimitsSupported); Assert.Equal(17, reply.Client.LimitsRevision);
        var exported = TransferDocuments.DecodeClient(reply.Client.Export()); Assert.Equal(reply.Client.Limits, exported.Limits);
        Assert.Throws<InvalidDataException>(() => AdminReply.Parse(Encoding.UTF8.GetBytes(json.Replace("\"revision\":17,", "")), op, "owner"));
    }
    [Fact]
    public void ConnectionLinkContainsNoAdministrativeLimitsOrOwnerCredentials()
    {
        var client = new AdminClientInfo { Label = "Laptop", Password = "ABCDEFGHJKLMNPQR", Hashes = "fixture_hash", Ports = "56000,56001,9000", Limits = new() { QuotaBytes = 1000 } };
        var link = client.ConnectionLink("203.0.113.2", "ssh.example");
        Assert.DoesNotContain("quota", link); Assert.DoesNotContain("ssh.example", link);
        Assert.Equal("203.0.113.2", ConnectionLink.Parse(link).Host);
    }
}

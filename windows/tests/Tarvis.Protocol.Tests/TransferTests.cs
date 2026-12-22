using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class TransferTests
{
    private static JsonObject Corpus() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "transfers-v1.json")))!.AsObject();
    [Fact]
    public void BothPlatformsDecryptRealAndroidAndDotnetEnvelopes()
    {
        var samples = Corpus()["encrypted"]!.AsArray(); Assert.Equal(4, samples.Count);
        Assert.Equal(new[] { "android", "windows" }, samples.Select(x => x!["origin"]!.GetValue<string>()).Distinct().Order());
        foreach (var sample in samples)
        {
            string envelope = sample!["envelope"]!.ToJsonString();
            TransferKind kind = sample["kind"]!.GetValue<string>() == "admin-settings" ? TransferKind.AdminSettings : TransferKind.ServerBackup;
            Assert.Equal(kind, TransferDocuments.Identify(envelope));
            Assert.Equal(sample["plaintext"]!.GetValue<string>(), TransferDocuments.Decrypt(envelope, sample["password"]!.GetValue<string>(), kind));
        }
    }
    [Fact]
    public void ClientRecordsFromBothPlatformsRetainAllFields()
    {
        var samples = Corpus()["clients"]!.AsArray(); Assert.Equal(2, samples.Count);
        foreach (var sample in samples)
        {
            string input = sample!["document"]!.ToJsonString(); var document = sample["document"]!;
            Assert.Equal(TransferKind.Client, TransferDocuments.Identify(input));
            var value = TransferDocuments.DecodeClient(input);
            Assert.Equal(document["password"]!.GetValue<string>(), value.Password); Assert.Equal(document["label"]!.GetValue<string>(), value.Label);
            Assert.Equal(document["vk_hash"]!.GetValue<string>(), value.Hashes); Assert.Equal(document["expires_at"]!.GetValue<long>(), value.ExpiresAt);
            Assert.Equal(document["created_at"]!.GetValue<long>(), value.CreatedAt); Assert.Equal(document["deactivated"]!.GetValue<bool>(), value.Deactivated);
            Assert.DoesNotContain(value.Password, value.ToString());
        }
    }
    [Theory]
    [InlineData(TransferKind.AdminSettings)] [InlineData(TransferKind.ServerBackup)]
    public void NewEncryptionUsesFreshSaltNonceAndPreservesUnicode(TransferKind kind)
    {
        const string plain = "{\"пример\":\"Пароль🔐 & + /\"}", password = "Тест🔐Password+2026";
        string first = TransferDocuments.Encrypt(plain, password, kind, "20"), second = TransferDocuments.Encrypt(plain, password, kind, "20");
        var a = JsonNode.Parse(first)!; var b = JsonNode.Parse(second)!;
        Assert.NotEqual(a["salt"]!.ToString(), b["salt"]!.ToString()); Assert.NotEqual(a["iv"]!.ToString(), b["iv"]!.ToString());
        Assert.Equal(plain, TransferDocuments.Decrypt(first, password, kind));
        Assert.Throws<FormatException>(() => TransferDocuments.Decrypt(first, "wrong-password", kind));
        byte[] data = Convert.FromBase64String(a["data"]!.GetValue<string>()); data[^1] ^= 1; a["data"] = Convert.ToBase64String(data);
        Assert.Throws<FormatException>(() => TransferDocuments.Decrypt(a.ToJsonString(), password, kind));
    }
    [Theory]
    [InlineData("iterations", "99999")] [InlineData("iterations", "1000001")]
    [InlineData("version", "2")] [InlineData("salt", "\"AA==\"")] [InlineData("iv", "\"AA==\"")]
    [InlineData("kdf", "\"not-supported\"")] [InlineData("kind", "\"server-backup\"")]
    [InlineData("data", "\"abc-_\"")]
    public void UntrustedEnvelopeParametersFailClosed(string field, string jsonValue)
    {
        var sample = Corpus()["encrypted"]![0]!; var envelope = sample["envelope"]!.DeepClone(); envelope[field] = JsonNode.Parse(jsonValue);
        Assert.Throws<FormatException>(() => TransferDocuments.Decrypt(envelope.ToJsonString(), sample["password"]!.GetValue<string>(), TransferKind.AdminSettings));
    }
    [Fact]
    public void AuthenticatedCompressedBombStillObeysPlaintextLimit()
    {
        var sample = Corpus()["encrypted"]![0]!; var envelope = sample["envelope"]!.DeepClone();
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, true)) gzip.Write(new byte[TransferDocuments.MaxPlaintextBytes + 1]);
        byte[] bytes = compressed.ToArray(), encrypted = new byte[bytes.Length + 16];
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(sample["password"]!.GetValue<string>(), Convert.FromBase64String(envelope["salt"]!.GetValue<string>()), 210000, HashAlgorithmName.SHA256, 32);
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(Convert.FromBase64String(envelope["iv"]!.GetValue<string>()), bytes, encrypted.AsSpan(0, bytes.Length), encrypted.AsSpan(bytes.Length));
        envelope["data"] = Convert.ToBase64String(encrypted);
        Assert.Throws<FormatException>(() => TransferDocuments.Decrypt(envelope.ToJsonString(), sample["password"]!.GetValue<string>(), TransferKind.AdminSettings));
    }
    [Fact]
    public async Task FileReaderAcceptsBomButRejectsMalformedUtf8AndLargeFiles()
    {
        string json = Corpus()["clients"]![0]!["document"]!.ToJsonString();
        Assert.Equal(json, await TransferDocuments.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes("\uFEFF" + json))));
        await Assert.ThrowsAsync<DecoderFallbackException>(() => TransferDocuments.ReadAsync(new MemoryStream([0xff, 0xff])));
        await Assert.ThrowsAsync<FormatException>(() => TransferDocuments.ReadAsync(new MemoryStream(new byte[TransferDocuments.MaxDocumentChars + 1])));
    }
    [Theory]
    [InlineData("@Иван_1-# [дом] * + `тест` \\")]
    [InlineData("-")]
    [InlineData("name&password=other#?")]
    public void ClientLabelsSurviveTransferAndNamedLinks(string name)
    {
        var client = new ClientTransfer { Password = "ABCDEFGHJKLMNPQR", Label = name, Hashes = "abcdefghijklmnop" };
        var imported = TransferDocuments.DecodeClient(TransferDocuments.EncodeClient(client));
        Assert.Equal(name, imported.Label);
        Assert.Equal(client.Password, imported.Password);
        var link = ConnectionLink.Build(new() { Host = "vpn.example.org", Password = imported.Password, Hashes = imported.Hashes, Name = imported.Label });
        var connection = ConnectionLink.Parse(link);
        Assert.Equal(name, connection.Name);
        Assert.Equal(client.Password, connection.Password);
        Assert.Equal(client.Hashes, connection.Hashes);
    }

    [Fact]
    public void ClientLabelAtServerUtf16LimitRetainsWholeEmoji()
    {
        string name = new string('a', 38) + "🐉";
        var client = new ClientTransfer { Password = "ABCDEFGHJKLMNPQR", Label = name };
        Assert.Equal(name, TransferDocuments.DecodeClient(TransferDocuments.EncodeClient(client)).Label);
    }

    [Fact]
    public void ClientPasswordAlphabetAndExpiryAreValidated()
    {
        var document = Corpus()["clients"]![0]!["document"]!.DeepClone();
        document["password"] = "0000000000000000"; Assert.Throws<FormatException>(() => TransferDocuments.DecodeClient(document.ToJsonString()));
        document["password"] = "ABCDEFGHJKLMNPQR"; document["expires_at"] = -1; Assert.Throws<FormatException>(() => TransferDocuments.DecodeClient(document.ToJsonString()));
        document["expires_at"] = 0; document["vk_hash"] = "https://example.com/not-a-call"; Assert.Throws<FormatException>(() => TransferDocuments.DecodeClient(document.ToJsonString()));
    }
    [Fact]
    public void ClassificationSeparatesAdminAndServerDataFromOrdinaryConnections()
    {
        Assert.Equal(TransferKind.PlainAdminSettings, TransferDocuments.Identify("{\"format\":\"wdtt-plus-admin-settings\",\"version\":1}"));
        Assert.Equal(TransferKind.PlainServerBackup, TransferDocuments.Identify("{\"format\":\"wdtt-server-backup\"}"));
        Assert.Throws<FormatException>(() => TransferDocuments.Identify("{\"format\":\"unknown\",\"version\":1}"));
    }
}

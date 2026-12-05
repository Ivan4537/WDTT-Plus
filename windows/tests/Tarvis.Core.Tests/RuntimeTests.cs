using System.Text;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class RuntimeTests
{
    private static StartRequest Request() => new()
    {
        DeviceId = Guid.NewGuid().ToString("D"),
        Connection = new() { Host = "vpn.example", Password = "golden-only-password", Hashes = "test_hash_one,test_hash_two", MaxWorkers = 18 }
    };
    [Fact]
    public void SecretsUseExistingStdinProtocolAndNeverArguments()
    {
        var request = Request(); string argv = string.Join(' ', TransportStart.Arguments(request, 12, 0, "192.0.2.53"));
        Assert.DoesNotContain(request.Connection.Password, argv); Assert.DoesNotContain("test_hash_one", argv);
        string payload = TransportStart.StartupLine(request)["START_CONFIG|".Length..].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
        using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
        Assert.Equal(request.Connection.Password, json.RootElement.GetProperty("connection_password").GetString());
        Assert.Equal(request.Connection.Hashes, json.RootElement.GetProperty("vk_hashes").GetString());
        Assert.DoesNotContain("golden", request.ToString()); Assert.DoesNotContain("golden", request.Connection.ToString());
    }
    [Fact]
    public void RedactsRawEncodedAndNewCredentialLines()
    {
        string secret = "a-private/value+123"; var redactor = new Redactor([secret]);
        foreach (string encoded in new[] { secret, Uri.EscapeDataString(secret), Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)) })
            Assert.DoesNotContain(encoded, redactor.Clean("error " + encoded));
        Assert.DoesNotContain("new-unknown", redactor.Clean("PrivateKey = new-unknown"));
        Assert.DoesNotContain("secret", redactor.Clean("https://example.org?token=secret"));
        Assert.DoesNotContain("unknown-value", redactor.Clean("token=unknown-value"));
    }
    [Fact]
    public void ProfileWorkerLimitRemainsAuthoritativeAtServiceBoundary()
    {
        var request = Request(); request.Workers = 27;
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
    }
    [Fact]
    public void RejectsProtocolInjectionAndUnknownMode()
    {
        var request = Request(); request.Connection.Password += "|malformed";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
        request = Request(); request.Mode = "unknown";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
    }
    [Fact]
    public void RejectsMoreThanFourHashesAndInvalidUnderlay()
    {
        var request = Request(); request.Connection.Hashes = "a,b,c,d,e";
        Assert.Throws<ArgumentException>(() => StartValidation.Validate(request));
        Assert.Throws<ArgumentException>(() => TransportStart.Arguments(Request(), 0, 0, "192.0.2.53"));
    }
    [Fact]
    public void ExactlyThreeProfilesAndStableRandomIdentitySurviveSerialization()
    {
        var store = new ProfileStore(); store.Validate();
        var copy = JsonSerializer.Deserialize<ProfileStore>(JsonSerializer.Serialize(store))!; copy.Validate();
        Assert.Equal(store.DeviceId, copy.DeviceId); Assert.Equal(3, copy.Profiles.Count);
        copy.Profiles.Add(new() { Slot = 3 }); Assert.Throws<InvalidDataException>(copy.Validate);
    }
}

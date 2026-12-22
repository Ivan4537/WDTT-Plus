using System.Text.Json.Nodes;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class ClientPresenceTests
{
    [Theory]
    [InlineData("online", 1000, 1000, "online")]
    [InlineData("offline", 1000, 1120, "offline")]
    [InlineData("online", 1000, 1121, "unknown")]
    [InlineData("online", 1031, 1000, "unknown")]
    [InlineData("future-state", 1000, 1000, "unknown")]
    [InlineData("", 0, 1000, "unknown")]
    public void PresenceRequiresAFreshExplicitServerSnapshot(string state, long checkedAt, long now, string expected)
        => Assert.Equal(expected, new AdminClientInfo { ConnectionState = state, ConnectionCheckedAt = checkedAt }.ConnectionStateAt(now));

    [Fact]
    public void OldServersDoNotInferPresenceFromActiveAccess()
    {
        var client = Assert.Single(AdminReply.Parse(AdminTests.Response(AdminTests.Client()), AdminOperation.List(), "owner").Clients);
        Assert.Equal("unknown", client.ConnectionStateAt(1000));
        Assert.Contains("Сервер не передал", client.DescribeConnection(1000));
    }

    [Fact]
    public void LiveFieldsPreserveTheMostRecentDeviceOrTransportContact()
    {
        var root = JsonNode.Parse(AdminTests.Response(AdminTests.Client()))!;
        var client = root["passwords"]![0]!;
        client["device_last_seen"] = 700;
        client["connection_last_seen"] = 990;
        client["connection_state"] = "offline";
        client["connection_checked_at"] = 1000;
        var parsed = Assert.Single(AdminReply.Parse(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()), AdminOperation.List(), "owner").Clients);
        Assert.Equal(990, parsed.LastSeen);
        Assert.Equal("offline", parsed.ConnectionStateAt(1000));
        Assert.Contains("Последняя связь", parsed.DescribeConnection(1000));
    }

    [Fact]
    public void PresencePollMergesOnlyMatchingConnectionFields()
    {
        var client = new AdminClientInfo { Password = "fixture", DeviceId = "device", Label = "Saved", Status = "active", Hashes = "hash", ExpiresAt = 9999 };
        client.ApplyPresence(new("fixture", "device", "online", 1000, 990));
        Assert.Equal("online", client.ConnectionStateAt(1000));
        Assert.Equal("Saved", client.Label); Assert.Equal("hash", client.Hashes); Assert.Equal(9999, client.ExpiresAt);
        client.ApplyPresence(new("fixture", "other", "online", 1000, 995));
        Assert.Equal("unknown", client.ConnectionStateAt(1000));
        Assert.Equal(990, client.LastSeen);
    }

    [Theory]
    [InlineData("[]", true)]
    [InlineData("[{\"password\":\"fixture\",\"device_id\":\"device\",\"connection_state\":\"online\",\"connection_checked_at\":1000,\"connection_last_seen\":990}]", true)]
    [InlineData("null", false)]
    [InlineData("[{\"password\":\"fixture\",\"connection_state\":\"online\"}]", false)]
    public void CompactPollingRepliesAreBoundedAndDoNotRequireProfileData(string payload, bool accepted)
    {
        byte[] response = System.Text.Encoding.UTF8.GetBytes("{\"ok\":true,\"presence\":" + payload + "}");
        if (accepted) Assert.NotNull(AdminReply.Parse(response, AdminOperation.Presence(), "owner"));
        else Assert.Throws<InvalidDataException>(() => AdminReply.Parse(response, AdminOperation.Presence(), "owner"));
    }
}

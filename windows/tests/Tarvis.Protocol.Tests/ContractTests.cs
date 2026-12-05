using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class ContractTests
{
    [Fact]
    public async Task CurrentIpcCarriesTypedTelemetryAndOldComponentVersionsAreDistinct()
    {
        Assert.NotEqual("Tarvis.Service.v5", PipeProtocol.PipeName);
        var response = new RpcResponse(PipeProtocol.Version, Guid.NewGuid(), true, "vpn_ready",
            new("vpn_ready", 0, 4, "vpn", "Ethernet", [], Workers: new(8, 1000, 9, 5, 3, 19, "reported")));
        using var stream = new MemoryStream(); await PipeProtocol.WriteAsync(stream, response, default); stream.Position = 0;
        var read = await PipeProtocol.ReadAsync<RpcResponse>(stream, default);
        Assert.Equal(response.Snapshot!.Workers, read.Snapshot!.Workers);
        Assert.Equal(19, read.Snapshot.Workers!.ServerVersion);
    }
    public static IEnumerable<object[]> Links()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "links-v1.json")));
        foreach (var item in json.RootElement.EnumerateArray()) yield return [item.GetProperty("id").GetString()!, item.Clone()];
    }
    [Theory, MemberData(nameof(Links))]
    public void AndroidLinkCorpus(string id, JsonElement fixture)
    {
        Assert.NotEmpty(id);
        string input = fixture.GetProperty("input").GetString()!;
        if (!fixture.GetProperty("valid").GetBoolean()) { Assert.Throws<FormatException>(() => ConnectionLink.Parse(input)); return; }
        var value = ConnectionLink.Parse(input);
        Assert.Equal(fixture.GetProperty("host").GetString(), value.Host);
        Assert.Equal(fixture.GetProperty("hashes").GetString(), value.Hashes);
        Assert.Equal(fixture.GetProperty("name").GetString(), value.Name);
        Assert.Equal(fixture.GetProperty("maxWorkers").GetInt32(), value.MaxWorkers);
    }

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(65537)] [InlineData(int.MaxValue)]
    public async Task RejectsFrameBeforeAllocatingBody(int length)
    {
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(header, length);
        await Assert.ThrowsAsync<InvalidDataException>(() => PipeProtocol.ReadAsync<RpcRequest>(new MemoryStream(header), default));
    }
    [Fact]
    public async Task TruncatedBodyIsRejected()
    {
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(header, 8);
        await Assert.ThrowsAsync<EndOfStreamException>(() => PipeProtocol.ReadAsync<RpcRequest>(new MemoryStream(header), default));
    }
    [Fact]
    public async Task UnknownRpcFieldsAreRejected()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("{\"version\":1,\"operation\":\"status\",\"executable\":\"untrusted.exe\"}");
        using var stream = new MemoryStream(); byte[] header = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        stream.Write(header); stream.Write(bytes); stream.Position = 0;
        await Assert.ThrowsAsync<JsonException>(() => PipeProtocol.ReadAsync<RpcRequest>(stream, default));
    }
    [Fact]
    public async Task IpcPreservesCorrelationAndDoesNotDowngradeVersion()
    {
        var request = new RpcRequest { Version = 27 };
        using var stream = new MemoryStream(); await PipeProtocol.WriteAsync(stream, request, default); stream.Position = 0;
        var decoded = await PipeProtocol.ReadAsync<RpcRequest>(stream, default);
        Assert.Equal(27, decoded.Version); Assert.Equal(request.Id, decoded.Id);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"id\":\"a165a15b-5bad-4a38-a31a-bb2f706216f5\",\"operation\":\"status\"}")]
    [InlineData("{\"version\":1,\"id\":\"a165a15b-5bad-4a38-a31a-bb2f706216f5\",\"operation\":null}")]
    [InlineData("{\"version\":1,\"id\":\"a165a15b-5bad-4a38-a31a-bb2f706216f5\",\"operation\":\"connect\",\"start\":{\"connection\":null}}")]
    public void MalformedRequestsCannotReachPrivilegedDispatch(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RpcRequest>(json, PipeProtocol.Json));

    [Theory]
    [InlineData("{\"options\":null}")]
    [InlineData("{\"options\":{\"proxyPassword\":null}}")]
    [InlineData("{\"options\":{\"proxyListen\":\"0.0.0.0\"}}")]
    [InlineData("{\"options\":{\"executable\":\"untrusted.exe\"}}")]
    public void RuntimeOptionsRemainTypedAndCannotWidenServiceAccess(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StartRequest>(json, PipeProtocol.Json));
    [Fact]
    public async Task ReportsAndOptionsRoundTripWithoutChangingNativeContract()
    {
        Assert.Equal(15, PipeProtocol.Version); Assert.EndsWith(".v15", PipeProtocol.PipeName);
        var request = new RpcRequest { Operation = "check_hashes", Start = new() { Options = new() { ProxyAuthentication = true, ProxyUsername = "fixture-user", ProxyPassword = "fixture-password" } } };
        using var stream = new MemoryStream(); await PipeProtocol.WriteAsync(stream, request, default); stream.Position = 0;
        var decoded = await PipeProtocol.ReadAsync<RpcRequest>(stream, default);
        Assert.Equal("check_hashes", decoded.Operation); Assert.Equal("fixture-password", decoded.Start!.Options.ProxyPassword);
        var response = new RpcResponse(PipeProtocol.Version, request.Id, true, "proxy_ready", new("proxy_ready", 2, 4, "auto", "Ethernet",
            [new(7, "warning", "Проверьте пароль", 3, 2, 123456) { Code = "main_password" }], ProxyPort: 1080, TransportEpoch: 5), new(4, 123, [new("http", "https_ok", 50, 204)], 5));
        stream.SetLength(0); await PipeProtocol.WriteAsync(stream, response, default); stream.Position = 0;
        var state = await PipeProtocol.ReadAsync<RpcResponse>(stream, default);
        Assert.Equal(1080, state.Snapshot!.ProxyPort); Assert.Equal(5, state.Check!.TransportEpoch); Assert.Equal(204, state.Check.Results[0].HttpStatus);
        var entry = Assert.Single(state.Snapshot.Logs); Assert.Equal(2, entry.Slot); Assert.Equal(123456, entry.Timestamp); Assert.Equal("main_password", entry.Code);
        Assert.DoesNotContain("fixture-password", JsonSerializer.Serialize(response, PipeProtocol.Json));
    }
    [Fact]
    public async Task TrustedResumeIsTypedAndStatusCannotContainSsidOrConnectionSecrets()
    {
        var resume = new TrustedResume(Guid.NewGuid(), Guid.NewGuid());
        var request = new RpcRequest { Operation = "resume_trusted", Resume = resume,
            Start = new() { ManagedProfile = true, TrustedNetworks = new() { Enabled = true, Ssids = ["Home,Guest", " Дом "] } } };
        using var stream = new MemoryStream();
        await PipeProtocol.WriteAsync(stream, request, default); stream.Position = 0;
        var decoded = await PipeProtocol.ReadAsync<RpcRequest>(stream, default);
        Assert.Equal(resume, decoded.Resume); Assert.True(decoded.Start!.ManagedProfile);
        Assert.Equal(request.Start.TrustedNetworks.Ssids, decoded.Start.TrustedNetworks.Ssids);
        var response = new RpcResponse(PipeProtocol.Version, request.Id, true, "trusted_resume_required",
            new("trusted_resume_required", 0, 1, "vpn", "Wireless80211", [], InstanceId: resume.InstanceId, TrustedResumeTicket: resume.Ticket));
        stream.SetLength(0); await PipeProtocol.WriteAsync(stream, response, default); stream.Position = 0;
        var state = await PipeProtocol.ReadAsync<RpcResponse>(stream, default);
        Assert.Equal(resume.Ticket, state.Snapshot!.TrustedResumeTicket);
        string json = JsonSerializer.Serialize(response, PipeProtocol.Json);
        Assert.DoesNotContain("Home", json); Assert.DoesNotContain("ssids", json); Assert.DoesNotContain("connection", json);
    }
    [Theory]
    [InlineData("{\"trustedNetworks\":null}")]
    [InlineData("{\"trustedNetworks\":{\"ssids\":null}}")]
    [InlineData("{\"trustedNetworks\":{\"executable\":\"untrusted.exe\"}}")]
    public void TrustedSettingsCannotAddAnExecutionPathOrNullPolicy(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StartRequest>(json, PipeProtocol.Json));
    [Theory]
    [InlineData("connect_if_idle")]
    [InlineData("connect_if_current")]
    public async Task ConditionalStartKeepsItsServiceInstanceAndGeneration(string operation)
    {
        var expected = new RuntimeExpectation(Guid.NewGuid(), 23);
        var request = new RpcRequest { Operation = operation, Start = new(), ExpectedRuntime = expected };
        using var stream = new MemoryStream(); await PipeProtocol.WriteAsync(stream, request, default); stream.Position = 0;
        var decoded = await PipeProtocol.ReadAsync<RpcRequest>(stream, default);
        Assert.Equal(expected, decoded.ExpectedRuntime); Assert.Equal(request.Id, decoded.Id);
        Assert.Equal(operation, decoded.Operation);
        Assert.NotEqual("Tarvis.Service.v9", PipeProtocol.PipeName);
    }
    [Fact]
    public void ConditionalStartCannotSmuggleUnknownPrivilegedParameters()
    {
        string json = "{\"version\":10,\"id\":\"a165a15b-5bad-4a38-a31a-bb2f706216f5\",\"operation\":\"connect_if_current\",\"expectedRuntime\":{\"instanceId\":\"a165a15b-5bad-4a38-a31a-bb2f706216f5\",\"generation\":1,\"executable\":\"untrusted.exe\"}}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RpcRequest>(json, PipeProtocol.Json));
    }
}

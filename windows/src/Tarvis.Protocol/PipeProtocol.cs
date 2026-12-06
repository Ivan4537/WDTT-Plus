using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tarvis.Protocol;

public sealed class RuntimeOptions
{
    public string Experiment { get; set; } = "auto";
    public string Fingerprint { get; set; } = "firefox";
    public bool HashFallback { get; set; } = true;
    public bool ConfigFirstStart { get; set; }
    public bool VkCallsPreflight { get; set; } = true;
    public string CaptchaMode { get; set; } = "auto";
    public bool ProxyUdp { get; set; } = true;
    public bool ProxyAuthentication { get; set; }
    public string ProxyUsername { get; set; } = "";
    public string ProxyPassword { get; set; } = "";
    public string ProxyAccess { get; set; } = "device";
    public string ProxyInterface { get; set; } = "";
    public bool VpnSharing { get; set; }
    public bool MobileUseHostVpn { get; set; }
    public string VpnSharingInterface { get; set; } = "";
    public override string ToString() => "RuntimeOptions [protected]";
}

public sealed class StartRequest
{
    public int Slot { get; set; }
    public ConnectionSettings Connection { get; set; } = new();
    public int Workers { get; set; } = 9;
    public string Mode { get; set; } = "auto";
    public int ProxyPort { get; set; } = 1080;
    public bool StreamOnly { get; set; }
    public string Sni { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public RuntimeOptions Options { get; set; } = new();
    public RoutingOptions Routing { get; set; } = new();
    public TrustedNetworkOptions TrustedNetworks { get; set; } = new();
    // Только признак необходимости свежей проверки; разрешения доступа остаются у пользователя.
    public bool ManagedProfile { get; set; }
    // Подтверждение относится только к одной команде и не сохраняется в профиле.
    public bool ConfirmRemoteDisconnect { get; set; }
    public bool VkAuthorized { get; set; }
    public bool VkTeams { get; set; }
    public string TeamsProfileId { get; set; } = "";
    public string VkAccountScope { get; set; } = "";
    public override string ToString() => "StartRequest [protected]";
}

public sealed class TrustedNetworkOptions
{
    public bool Enabled { get; set; }
    public string[] Ssids { get; set; } = [];
    public override string ToString() => "TrustedNetworkOptions [protected]";
}

public sealed record TrustedResume(Guid InstanceId, Guid Ticket);

public sealed record TeamsSessionScope(string DeviceId, int Slot, string ProfileId);
public sealed record RuntimeExpectation(Guid InstanceId, long Generation);
public sealed record SharingRelease(Guid LeaseId);

public sealed class RpcRequest
{
    [JsonRequired]
    public int Version { get; set; } = PipeProtocol.Version;
    [JsonRequired]
    public Guid Id { get; set; } = Guid.NewGuid();
    [JsonRequired]
    public string Operation { get; set; } = "status";
    public StartRequest? Start { get; set; }
    public CaptchaAnswer? Captcha { get; set; }
    public TrustedResume? Resume { get; set; }
    public RuntimeExpectation? ExpectedRuntime { get; set; }
    public SharingRelease? Sharing { get; set; }
    public VkTurnAnswer? VkTurn { get; set; }
    public TeamsSessionScope? Teams { get; set; }
    public override string ToString() => "RpcRequest [protected]";
}

public sealed record LogEntry(long Sequence, string Level, string Message, int Repeats, int? Slot = null, long Timestamp = 0)
{
    public string Code { get; init; } = "";
}
public sealed record HashCheck(int Index, string State);
public sealed record VkTurnPrompt(Guid InstanceId, long Generation, int Slot, string Scope, string RequestId, string HashDigest, int Group, string Kind, long ExpiresAt, string Hash = "")
{ public override string ToString() => "VkTurnPrompt [protected]"; }
public sealed class VkTurnAnswer
{
    public Guid InstanceId { get; set; }
    public long Generation { get; set; }
    public string RequestId { get; set; } = "";
    public string Payload { get; set; } = "";
    public override string ToString() => "VkTurnAnswer [protected]";
}
public sealed record ProbeResult(string Protocol, string Code, long Milliseconds, int? HttpStatus = null);
public sealed record ProxyCheck(long Generation, long CheckedAt, IReadOnlyList<ProbeResult> Results, long TransportEpoch = 0);
public sealed record WorkerTelemetry(long Sequence, long SampledAt, int Requested, int Registered, int Eligible, int? ServerVersion, string ServerVersionState);
public sealed record SessionTrafficSnapshot(Guid SessionId, long Revision, long StartedAt, long Downloaded, long Uploaded,
    decimal? DownloadBitsPerSecond, decimal? UploadBitsPerSecond, long SampledAt);
public sealed record VpnSharingSnapshot(Guid LeaseId, string State, string InterfaceId, string NetworkName, string Address, string Code = "", bool IncludesHost = false);
public sealed record NetworkCandidate(string InterfaceId, string Name, string Address, string AllowedCidr, string Kind, bool HasGateway, string State = "ready");
public sealed record ServiceSnapshot(string State, int? Slot, long Generation, string Mode, string InterfaceType, IReadOnlyList<LogEntry> Logs,
    int ProxyPort = 0, bool ProxyAuthentication = false, string TransportPath = "", long StartedAt = 0,
    string RuntimeVersion = "", IReadOnlyList<HashCheck>? HashChecks = null, Guid InstanceId = default, long TransportEpoch = 0,
    uint VpnInterfaceIndex = 0, int PendingCaptchas = 0, string RoutingMode = "all", Guid TrustedResumeTicket = default,
    WorkerTelemetry? Workers = null, string TrafficStatus = "", SessionTrafficSnapshot? Traffic = null,
    string ProxyAccess = "device", string ProxyLanAddress = "", VpnSharingSnapshot? Sharing = null, int PendingVkRequests = 0, bool VkAuthorized = false, long HashCheckAvailableAt = 0, bool VkTeams = false, IReadOnlyList<TeamsIssue>? TeamsIssues = null);
public sealed record TeamsIssue(int Group, string Stage, string Code, bool Retrying);
public sealed record ProxyAccessDetails(Guid InstanceId, long Generation, string Username, string Password)
{
    public override string ToString() => "ProxyAccessDetails [protected]";
}
public sealed record RpcResponse(int Version, Guid Id, bool Ok, string Code, ServiceSnapshot? Snapshot = null, ProxyCheck? Check = null, CaptchaPrompt? Prompt = null, ProxyAccessDetails? Proxy = null, IReadOnlyList<NetworkCandidate>? Networks = null, VkTurnPrompt? VkTurn = null);

public static class PipeProtocol
{
    public const int Version = 16;
    public const int MaxFrameBytes = 64 * 1024;
    public const string PipeName = "Tarvis.Service.v16";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, RespectNullableAnnotations = true
    };

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        try
        {
            if (bytes.Length is < 1 or > MaxFrameBytes) throw new InvalidDataException("IPC frame size");
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
            await stream.WriteAsync(header, token);
            await stream.WriteAsync(bytes, token);
            await stream.FlushAsync(token);
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size is < 1 or > MaxFrameBytes) throw new InvalidDataException("IPC frame size");
        byte[] bytes = new byte[size];
        try
        {
            await stream.ReadExactlyAsync(bytes, token);
            return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("IPC payload");
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }

    public static async Task WriteResponseAsync(Stream stream, RpcResponse response, CancellationToken token)
    {
        await WriteAsync(stream, response, token);
        // DisconnectNamedPipe выбрасывает непрочитанный ответ; FlushAsync лишь
        // очищает буфер .NET. Клиент закрывает канал после чтения одного ответа.
        // Ожидание закрытия асинхронно и ограничено сроком запроса, поэтому
        // зависший клиент не удерживает слушатель при остановке службы.
        if (await stream.ReadAsync(new byte[1], token) != 0)
            throw new InvalidDataException("One request per pipe connection required");
    }
}

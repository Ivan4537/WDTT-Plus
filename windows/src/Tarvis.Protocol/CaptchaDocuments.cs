namespace Tarvis.Protocol;

// Только защищённый IPC по запросу foreground. Не включается в Snapshot/журналы.
public sealed class CaptchaPrompt
{
    public Guid InstanceId { get; set; }
    public long Generation { get; set; }
    public string RequestId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Mode { get; set; } = "manual";
    public long ExpiresAt { get; set; }
    public override string ToString() => "CaptchaPrompt [protected]";
}
public sealed class CaptchaAnswer
{
    public Guid InstanceId { get; set; }
    public long Generation { get; set; }
    public string RequestId { get; set; } = "";
    public string Result { get; set; } = "";
    public override string ToString() => "CaptchaAnswer [protected]";
}

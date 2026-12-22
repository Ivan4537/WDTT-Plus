namespace Tarvis.Admin;

public sealed record AdminClientPresence(string Password, string DeviceId, string State, long CheckedAt, long LastSeen)
{
    public override string ToString() => "AdminClientPresence [protected]";
}

using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using Tarvis.Admin;

namespace Tarvis.Core.Tests;

public sealed class SshFailureMappingTests
{
    [Theory]
    [InlineData(DisconnectReason.ConnectionLost, "connection_closed")]
    [InlineData(DisconnectReason.KeyExchangeFailed, "ssh_protocol")]
    [InlineData(DisconnectReason.MacError, "ssh_protocol")]
    public void LostConnectionIsDistinctFromAnIncompatibleOrInvalidSshHandshake(DisconnectReason reason, string code)
    {
        var error = new SshConnectionException("untrusted peer text", reason);
        Assert.Equal(code, SshFailures.ConnectionCode(error, default));
        Assert.DoesNotContain("untrusted peer text", new AdminException(code).Message);
    }
}

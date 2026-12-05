using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace Tarvis.Platform;

public sealed class RemoteManagementException() : InvalidOperationException("Remote management confirmation required");

public static class RemoteManagement
{
    public static bool HasActiveConnection()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
        int rdpPort = key?.GetValue("PortNumber") is int port && port is > 0 and <= 65535 ? port : 3389;
        return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c =>
            c.State == TcpState.Established && (c.LocalEndPoint.Port == rdpPort || c.LocalEndPoint.Port is 5985 or 5986) &&
            !IPAddress.IsLoopback(c.RemoteEndPoint.Address));
    }
}

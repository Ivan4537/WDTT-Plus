using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Tarvis.Platform;

public sealed record SharingIp(string Address, int Prefix);
public sealed record SharingAddress(bool Dhcp, SharingIp[] Addresses, string[] Dns)
{
    public static NetworkInterface? Find(Guid id) => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(value => Guid.TryParse(value.Id, out var found) && found == id);
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static SharingAddress Read(Guid id) => Read(id, configuredOnly: false);
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static SharingAddress Read(Guid id, bool configuredOnly)
    {
        var network = Find(id) ?? throw new IOException("Sharing interface unavailable");
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{" + id.ToString("D") + "}")
            ?? throw new IOException("Sharing IPv4 configuration unavailable");
        string[] dns = (key.GetValue("NameServer") as string ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        bool dhcp = Convert.ToInt32(key.GetValue("EnableDHCP", 0), System.Globalization.CultureInfo.InvariantCulture) != 0;
        var result = new SharingAddress(dhcp,
            network.GetIPProperties().UnicastAddresses.Where(value => value.Address.AddressFamily == AddressFamily.InterNetwork &&
                (!configuredOnly || dhcp || !IsAutomaticLinkLocal(value.Address, value.PrefixLength, value.PrefixOrigin, value.SuffixOrigin)))
                .Select(value => new SharingIp(value.Address.ToString(), value.PrefixLength)).OrderBy(value => value.Address, StringComparer.Ordinal).ToArray(), dns);
        result.Validate(); return result;
    }
    // Windows can report its temporary APIPA address alongside the static ICS gateway.
    // A manually configured link-local address belongs to the user and must be preserved.
    internal static bool IsAutomaticLinkLocal(IPAddress address, int prefix, PrefixOrigin origin, SuffixOrigin suffix) =>
        prefix == 16 && origin == PrefixOrigin.WellKnown && suffix == SuffixOrigin.LinkLayerAddress &&
        address.GetAddressBytes() is [169, 254, _, _];

    public void Validate()
    {
        if (Addresses == null || Dns == null || Addresses.Length > 4 || !Dhcp && Addresses.Length == 0 || Addresses.Any(value => value == null || value.Prefix is < 1 or > 32 || !IsV4(value.Address)) ||
            Dns.Length > 4 || Dns.Any(value => !IsV4(value))) throw new IOException("Unsupported sharing IPv4 configuration");
    }
    private static bool IsV4(string text) => IPAddress.TryParse(text, out var value) && value.AddressFamily == AddressFamily.InterNetwork && text == value.ToString();
    public bool Same(SharingAddress other) => Dhcp == other.Dhcp && (Dhcp || Addresses.SequenceEqual(other.Addresses)) && Dns.SequenceEqual(other.Dns);
    public async Task RestoreAsync(Guid id)
    {
        Validate();
        var nic = Find(id) ?? throw new IOException("Sharing interface unavailable");
        string index = nic.GetIPProperties().GetIPv4Properties()!.Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Dhcp) await Netsh("interface", "ipv4", "set", "address", "name=" + index, "source=dhcp");
        else
        {
            for (int i = 0; i < Addresses.Length; i++)
            {
                var ip = Addresses[i]; uint mask = uint.MaxValue << (32 - ip.Prefix);
                string netmask = $"{mask >> 24}.{mask >> 16 & 255}.{mask >> 8 & 255}.{mask & 255}";
                if (i == 0) await Netsh("interface", "ipv4", "set", "address", "name=" + index, "source=static", "address=" + ip.Address, "mask=" + netmask, "gateway=none", "store=persistent");
                else await Netsh("interface", "ipv4", "add", "address", "name=" + index, "address=" + ip.Address, "mask=" + netmask, "store=persistent");
            }
        }
        if (Dns.Length == 0) await Netsh("interface", "ipv4", "set", "dnsservers", "name=" + index, "source=dhcp");
        else for (int i = 0; i < Dns.Length; i++)
        {
            if (i == 0) await Netsh("interface", "ipv4", "set", "dnsservers", "name=" + index, "source=static", "address=" + Dns[i], "validate=no");
            else await Netsh("interface", "ipv4", "add", "dnsservers", "name=" + index, "address=" + Dns[i], "index=" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "validate=no");
        }
    }
    private static async Task Netsh(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new IOException("Network configuration failed");
        var output = child.StandardOutput.ReadToEndAsync(); var errors = child.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await child.WaitForExitAsync(timeout.Token); }
        catch { if (!child.HasExited) child.Kill(true); await child.WaitForExitAsync(); throw; }
        await Task.WhenAll(output, errors);
        if (child.ExitCode != 0) throw new IOException("Network configuration failed");
    }
}

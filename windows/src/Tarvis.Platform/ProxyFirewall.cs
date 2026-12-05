using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Platform;

public sealed class ProxyFirewallException(bool policyBlocked = false) : IOException("Proxy firewall configuration unavailable")
{
    public string Code => policyBlocked ? "proxy_firewall_policy" : "proxy_firewall";
}

// These inbound exceptions belong only to the current native proxy process,
// exact selected IPv4 and bounded LAN subnet. Never change firewall defaults,
// existing rules, outbound policy, or another VPN's filters.
public sealed class ProxyFirewall : IDisposable
{
    private const string Prefix = "Tarvis.Proxy.";
    private const string Group = "TARVIS local proxy";
    private readonly List<string> names = [];
    private ProxyFirewall() { }

    public static void CheckAvailable()
    {
        object? instance = null;
        try { instance = Create("HNetCfg.FwPolicy2"); dynamic policy = instance; if ((int)policy.LocalPolicyModifyState != 0) throw new ProxyFirewallException(policyBlocked: true); }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { throw new ProxyFirewallException(); }
        finally { if (instance != null) Release(instance); }
    }

    public static ProxyFirewall Open(string executable, ProxyNetworkBinding network, int port, bool udp)
    {
        _ = ProxyNetworking.ListenAddresses("lan", port, network);
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable)) throw new ProxyFirewallException();
        var lease = new ProxyFirewall();
        try
        {
            dynamic policy = Create("HNetCfg.FwPolicy2");
            try
            {
                if ((int)policy.LocalPolicyModifyState != 0) throw new ProxyFirewallException(policyBlocked: true);
                dynamic rules = policy.Rules;
                try
                {
                    foreach (int protocol in udp ? new[] { 6, 17 } : new[] { 6 })
                    {
                        dynamic rule = Create("HNetCfg.FWRule");
                        string name = Prefix + Guid.NewGuid().ToString("N");
                        try
                        {
                            rule.Name = name; rule.Grouping = Group;
                            rule.Description = "Temporary authenticated TARVIS proxy access on the selected LAN.";
                            rule.ApplicationName = executable; rule.ServiceName = "Tarvis.Service"; rule.Protocol = protocol;
                            rule.LocalPorts = protocol == 6 ? port.ToString(CultureInfo.InvariantCulture) : "*"; // SOCKS UDP associations use ephemeral ports.
                            rule.LocalAddresses = network.Address; rule.RemoteAddresses = network.AllowedCidr;
                            rule.Direction = 1; rule.Action = 1; rule.Profiles = int.MaxValue;
                            rule.Enabled = true; rule.EdgeTraversal = false;
                            lease.names.Add(name); rules.Add(rule);
                        }
                        finally { Release(rule); }
                    }
                }
                finally { Release(rules); }
            }
            finally { Release(policy); }
            return lease;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or ProxyFirewallException)
        { try { lease.Dispose(); } catch (COMException) { } throw error is ProxyFirewallException known ? known : new ProxyFirewallException(); }
    }

    public static void RemoveStale(string executable)
    {
        dynamic policy = Create("HNetCfg.FwPolicy2");
        try
        {
            dynamic rules = policy.Rules;
            try
            {
                var stale = new List<string>();
                foreach (dynamic rule in (IEnumerable)rules)
                    try
                    {
                        if (((string)rule.Name).StartsWith(Prefix, StringComparison.Ordinal) && (string)rule.Grouping == Group &&
                            string.Equals((string)rule.ApplicationName, executable, StringComparison.OrdinalIgnoreCase)) stale.Add((string)rule.Name);
                    }
                    finally { Release(rule); }
                foreach (string name in stale) rules.Remove(name);
            }
            finally { Release(rules); }
        }
        finally { Release(policy); }
    }

    public void Dispose()
    {
        if (names.Count == 0) return;
        dynamic policy = Create("HNetCfg.FwPolicy2");
        try
        {
            dynamic rules = policy.Rules;
            try { foreach (string name in names.ToArray()) { rules.Remove(name); names.Remove(name); } }
            finally { Release(rules); }
        }
        finally { Release(policy); }
    }

    private static object Create(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;
    private static void Release(object value) { if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
}

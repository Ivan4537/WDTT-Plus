using System.Collections;
using System.Runtime.InteropServices;

namespace Tarvis.Platform;

public sealed record SharingConnection(Guid Id, string Name, bool Enabled, int? Role);

public static partial class InternetSharing
{
    // ICS roles come from Windows, not address prefixes or translated NIC names.
    // Enumeration is read-only and never enables sharing or starts a hotspot.
    private static IReadOnlyList<SharingConnection> ReadDirect(IcsComTrace? trace = null, string phase = "read")
    {
        T Read<T>(string method, Func<T> read, Guid? id = null) => trace == null ? read() : trace.Call(phase, method, id, read);
        object? manager = null, connections = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.HNetShare");
            if (type == null) return [];
            manager = Read("HNetCfg.HNetShare.CreateInstance", () => Activator.CreateInstance(type))!;
            if (phase != "read") trace?.Observe(phase + "-capability", () => Read<bool>("INetSharingManager.SharingInstalled", () => (bool)((dynamic)manager).SharingInstalled));
            connections = Read<object>("INetSharingManager.EnumEveryConnection", () => ((dynamic)manager).EnumEveryConnection);
            var result = new List<SharingConnection>();
            foreach (object connection in (IEnumerable)connections)
            {
                object? properties = null, configuration = null;
                try
                {
                    properties = Read<object>("INetSharingManager.NetConnectionProps", () => ((dynamic)manager).NetConnectionProps(connection));
                    configuration = Read<object>("INetSharingManager.INetSharingConfigurationForINetConnection", () => ((dynamic)manager).INetSharingConfigurationForINetConnection(connection));
                    if (!Guid.TryParse(Read<string>("INetConnectionProps.Guid", () => (string)((dynamic)properties).Guid), out var id)) continue;
                    bool enabled = Read<bool>("INetSharingConfiguration.SharingEnabled", () => (bool)((dynamic)configuration).SharingEnabled, id);
                    int? role = enabled ? Read<int>("INetSharingConfiguration.SharingConnectionType", () => (int)((dynamic)configuration).SharingConnectionType, id) : null;
                    trace?.State(phase, id, enabled, role);
                    if (phase != "read") trace?.Observe(phase + "-properties", () =>
                    {
                        Read<int>("INetConnectionProps.Status", () => (int)((dynamic)properties).Status, id);
                        Read<int>("INetConnectionProps.MediaType", () => (int)((dynamic)properties).MediaType, id);
                        Read<int>("INetConnectionProps.Characteristics", () => (int)((dynamic)properties).Characteristics, id);
                    });
                    result.Add(new(id, (string)((dynamic)properties).Name, enabled, role));
                }
                finally { Release(configuration); Release(properties); Release(connection); }
            }
            return result;
        }
        finally { Release(connections); Release(manager); }
    }

    internal static void Release(object? value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    private static void SetRoleDirect(Guid id, int? role, IcsComTrace? requestTrace = null)
    {
        if (id == Guid.Empty || role is not (null or 0 or 1)) throw new ArgumentException("Invalid sharing role");
        var trace = requestTrace ?? IcsComTrace.Start(id, role);
        T Call<T>(string method, Func<T> call) => trace == null ? call() : trace.Call("mutation", method, id, call);
        trace?.Observe("before", () => ReadDirect(trace, "before"));
        object? manager = null, connections = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.HNetShare") ?? throw new NotSupportedException("ICS unavailable");
            manager = Call("HNetCfg.HNetShare.CreateInstance", () => Activator.CreateInstance(type))!;
            connections = Call<object>("INetSharingManager.EnumEveryConnection", () => ((dynamic)manager).EnumEveryConnection);
            foreach (object connection in (IEnumerable)connections)
            {
                object? properties = null, configuration = null;
                try
                {
                    properties = Call<object>("INetSharingManager.NetConnectionProps", () => ((dynamic)manager).NetConnectionProps(connection));
                    if (!Guid.TryParse(Call<string>("INetConnectionProps.Guid", () => (string)((dynamic)properties).Guid), out var current) || current != id) continue;
                    configuration = Call<object>("INetSharingManager.INetSharingConfigurationForINetConnection", () => ((dynamic)manager).INetSharingConfigurationForINetConnection(connection));
                    bool enabled = Call<bool>("INetSharingConfiguration.SharingEnabled", () => (bool)((dynamic)configuration).SharingEnabled);
                    int? actualRole = enabled && role.HasValue ? Call<int>("INetSharingConfiguration.SharingConnectionType", () => (int)((dynamic)configuration).SharingConnectionType) : null;
                    trace?.Observe("target-before", () =>
                    {
                        int? observed = enabled ? actualRole ?? trace.Call("target-before", "INetSharingConfiguration.SharingConnectionType", id, () => (int)((dynamic)configuration).SharingConnectionType) : null;
                        trace.State("target-before", id, enabled, observed);
                    });
                    try
                    {
                        if (role == null && enabled)
                            Call("INetSharingConfiguration.DisableSharing", () => { ((dynamic)configuration).DisableSharing(); return 0; });
                        else if (role.HasValue && (!enabled || actualRole != role.Value))
                            Call("INetSharingConfiguration.EnableSharing", () => { ((dynamic)configuration).EnableSharing(role.Value); return 0; });
                        else trace?.Record("mutation", "SetRole", "already-matches", id);
                    }
                    finally
                    {
                        trace?.Observe("target-after", () =>
                        {
                            bool after = trace.Call("target-after", "INetSharingConfiguration.SharingEnabled", id, () => (bool)((dynamic)configuration).SharingEnabled);
                            int? afterRole = after ? trace.Call("target-after", "INetSharingConfiguration.SharingConnectionType", id, () => (int)((dynamic)configuration).SharingConnectionType) : null;
                            trace.State("target-after", id, after, afterRole);
                        });
                    }
                    return;
                }
                finally { Release(configuration); Release(properties); Release(connection); }
            }
            throw new IOException("Sharing interface unavailable");
        }
        finally
        {
            Release(connections); Release(manager);
            trace?.Observe("after", () => ReadDirect(trace, "after"));
            trace?.Record("request", "SetRole", "end");
        }
    }
}

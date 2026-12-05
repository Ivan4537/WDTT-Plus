using System.Text;
using System.Text.Json;

namespace Tarvis.Platform;

// No SSID, Wi-Fi password, profile or external exception text is accepted here.
// Interactive-user diagnostics complement the service-only ICS COM log.
internal static class MobileHotspotTrace
{
    private static readonly object Gate = new();
    internal static void Record(string action, Guid source, Guid target, string status, string state,
        long elapsedMs = 0, int? hresult = null, int? adapters = null, string? phase = null,
        string[]? errorCodes = null, bool? hasDetails = null)
    {
#if TARVIS_ICS_COM_DIAGNOSTICS
        try
        {
            lock (Gate)
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis", "hotspot-events.log");
                for (FileSystemInfo? item = new FileInfo(path); item != null;
                    item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
                    if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) return;
                if (File.Exists(path + ".previous") && File.GetAttributes(path + ".previous").HasFlag(FileAttributes.ReparsePoint)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length >= 128 * 1024) File.Move(path, path + ".previous", true);
                File.AppendAllText(path, JsonSerializer.Serialize(new { schema = 1, time = DateTimeOffset.Now.ToString("O"),
                    pid = Environment.ProcessId, thread = Environment.CurrentManagedThreadId,
                    apartment = Thread.CurrentThread.GetApartmentState().ToString(), phase,
                    action, source, target, status, state, elapsed_ms = elapsedMs,
                    hresult = hresult.HasValue ? $"0x{hresult:X8}" : null, adapters,
                    error_codes = errorCodes, has_details = hasDetails,
                    platform_mvid = typeof(MobileHotspotTrace).Module.ModuleVersionId }) + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch { /* Optional diagnostics must not change hotspot behavior. */ }
#endif
    }
}

using System.Text;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class FailureLog
{
    private static readonly object gate = new();
    private static long lastTimestamp;
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis", "interface-errors.log");
    public static long Record(Exception error, FailureArea area, string? code = null, JournalOperation? operation = null)
    {
        var at = DateTimeOffset.UtcNow;
        try
        {
            lock (gate)
            {
                at = new DateTimeOffset(Math.Max(at.UtcTicks, lastTimestamp + 1), TimeSpan.Zero);
                lastTimestamp = at.UtcTicks;
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path, FailureDiagnostics.Format(error, area, code, operation, at) + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { /* Diagnostics must never cause a second failure. */ }
        return at.UtcTicks;
    }
    public static string Read()
    {
        try
        {
            lock (gate)
            {
                if (!File.Exists(FilePath)) return "";
                using var reader = File.OpenText(FilePath);
                char[] buffer = new char[96 * 1024];
                int length = reader.ReadBlock(buffer, 0, buffer.Length);
                return new string(buffer, 0, length);
            }
        }
        catch { return ""; }
    }
}

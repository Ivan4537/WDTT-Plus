using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tarvis.Core;

// Application preferences, independent of VPN profiles and their edit/save state.
public sealed class AutomaticUpdateSettings
{
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 30;
    public bool IncludePrereleases { get; set; }
    public long PostponedUntil { get; set; }
    public long LastCheckedAt { get; set; }
    public static readonly int[] Intervals = [30, 60, 360, 1440];
    public bool CanCheck(long now, bool foreground = false) => Enabled && now >= PostponedUntil &&
        (LastCheckedAt == 0 || now < LastCheckedAt || now - LastCheckedAt >=
            TimeSpan.FromMinutes(foreground ? Math.Min(5, IntervalMinutes) : IntervalMinutes).TotalMilliseconds);
    public void Postpone(long now) => PostponedUntil = checked(now + (long)TimeSpan.FromHours(24).TotalMilliseconds);
    public void Validate()
    {
        if (!Intervals.Contains(IntervalMinutes) || PostponedUntil < 0 || LastCheckedAt < 0)
            throw new InvalidDataException("Некорректные настройки обновлений.");
    }
}

public sealed class AutomaticUpdateSettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 4, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly string path = Path.GetFullPath(path);
    public AutomaticUpdateSettings Load(bool betaDefault = false)
    {
        CheckPath();
        if (!File.Exists(path)) return new() { IncludePrereleases = betaDefault };
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 4096) throw new InvalidDataException("Настройки обновлений повреждены.");
        var result = JsonSerializer.Deserialize<AutomaticUpdateSettings>(stream, Json) ?? throw new InvalidDataException();
        result.Validate(); return result;
    }
    public void Save(AutomaticUpdateSettings value)
    {
        value.Validate(); CheckPath(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, value, Json); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
    private void CheckPath()
    {
        for (var item = new FileInfo(path) as FileSystemInfo; item != null;
            item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Настройки обновлений содержат перенаправление.");
    }
}

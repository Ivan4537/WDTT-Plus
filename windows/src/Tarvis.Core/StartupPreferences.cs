using System.Text.Json;
using System.Text.Json.Serialization;
using Tarvis.Protocol;

namespace Tarvis.Core;

public enum StartupConnectionMode { None, Always, Restore }

public sealed record StartupResume(int Slot, string Identity, long RecordedAt);

public sealed record StartupPreferences
{
    public StartupConnectionMode Mode { get; init; } = StartupConnectionMode.Restore;
    public bool ModeSelected { get; init; }
    public int? ProfileSlot { get; init; }
    public StartupResume? Resume { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || ProfileSlot is < 0 or > 2 || Resume is { } r &&
            (r.Slot is < 0 or > 2 || r.RecordedAt <= 0 || r.Identity == null || r.Identity.Length != 64 || !r.Identity.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Настройки автозапуска повреждены.");
    }
    public int? Target(ProfileStore store) => Mode switch {
        StartupConnectionMode.Always => ProfileSlot ?? store.SelectedSlot,
        StartupConnectionMode.Restore => Resume?.Slot,
        _ => null
    };
    public static ProfileStore AtSlot(ProfileStore store, int slot)
    {
        if (slot is < 0 or > 2) throw new InvalidDataException();
        var copy = ProfileEdits.Clone(store); copy.SelectedSlot = slot; return copy;
    }
    public bool MatchesResume(ProfileStore store, int slot) => Mode != StartupConnectionMode.Restore ||
        Resume is { } resume && resume.Slot == slot &&
        AutomaticStartupProfile.Identity(AtSlot(store, slot)) == resume.Identity;
}

// Independent, protected user preferences. No profile edits and no credentials in JSON files.
public sealed class StartupPreferencesStore(string path, IProfileProtection protection)
{
    private readonly string path = Path.GetFullPath(path);
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 4, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public StartupPreferences Load(bool legacyEnabled = false)
    {
        CheckPath();
        if (!File.Exists(path)) return new() { Mode = legacyEnabled ? StartupConnectionMode.Always : StartupConnectionMode.Restore };
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 16384) throw new InvalidDataException();
        byte[] bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
        byte[] plaintext = protection.Unprotect(bytes);
        var value = JsonSerializer.Deserialize<StartupPreferences>(plaintext, Json) ?? throw new InvalidDataException();
        value.Validate();
        using var document = JsonDocument.Parse(plaintext);
        // Older builds wrote the tray-only default even when startup had never
        // been enabled. Migrate that inactive default once; keep configured modes.
        if (!document.RootElement.TryGetProperty(nameof(StartupPreferences.ModeSelected), out _) &&
            !legacyEnabled && value.Mode == StartupConnectionMode.None)
            value = value with { Mode = StartupConnectionMode.Restore };
        return value;
    }
    public void Save(StartupPreferences value)
    {
        value.Validate(); CheckPath(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] bytes = protection.Protect(JsonSerializer.SerializeToUtf8Bytes(value, Json));
            if (bytes.Length > 16384) throw new InvalidDataException();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
    private void CheckPath()
    {
        for (FileSystemInfo? item = new FileInfo(path); item != null;
            item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Путь настроек содержит перенаправление.");
    }
}

// A shutdown query can be cancelled; Restart Manager is not a Windows logoff.
public sealed class StartupSessionEnd
{
    public bool Pending { get; private set; }
    private StartupResume? resume;
    public void Query(StartupResume? active, bool applicationOnly)
    { Pending = !applicationOnly; resume = applicationOnly ? null : active; }
    public (bool Commit, StartupResume? Resume) End(bool ending, bool applicationOnly)
    {
        var result = (Commit: ending && !applicationOnly && Pending, Resume: resume);
        Pending = false; resume = null; return result;
    }
}

public sealed class StartupConnectionHistory
{
    private (Guid Instance, long Generation, int? Slot, string Mode) runtime;
    public StartupResume? Resume { get; private set; }
    public void Observe(ServiceSnapshot snapshot, Func<int, StartupResume?> capture)
    {
        var key = (snapshot.InstanceId, snapshot.Generation, snapshot.Slot, snapshot.Mode);
        bool ready = snapshot.State is "vpn_ready" or "proxy_ready";
        bool transient = snapshot.State is "connecting" or "waiting_network";
        if (snapshot.InstanceId == Guid.Empty || snapshot.Slot == null || TrafficAvailability.Blocked(snapshot.TrafficStatus) || !ready && !transient)
        { Clear(); return; }
        if (runtime != key) { Resume = null; runtime = key; }
        if (ready && Resume == null) Resume = capture(snapshot.Slot!.Value);
    }
    public void Clear() { Resume = null; runtime = default; }
}

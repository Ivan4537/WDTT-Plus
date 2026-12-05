using System.Security.Cryptography;
using System.Text.Json;

namespace Tarvis.Core;

public interface IProfileProtection
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

// File transactions are independent of WinUI/DPAPI and exercised on every CI OS.
// The Windows frontend supplies CurrentUser DPAPI; the service does not use this.
public sealed class ProfileRepository(string directory, IProfileProtection protection) : IProfileVault
{
    private const int MaxBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 16, RespectNullableAnnotations = true };
    private string FilePath => Path.Combine(directory, "profiles.dpapi");

    public ProfileStore Load()
    {
        using var lease = Lock();
        if (File.Exists(FilePath))
        {
            var saved = Read();
            if (saved.InitializeDefaultMode())
            {
                saved.StorageRevision = checked(saved.StorageRevision + 1);
                Write(saved);
            }
            RetireBrowsers(saved); return saved;
        }
        var value = new ProfileStore();
        value.InitializeDefaultMode();
        Write(value); // persist the installation UUID on first load, before use
        return value;
    }

    public void Save(ProfileStore value)
    {
        value.Validate();
        using var lease = Lock();
        if (!File.Exists(FilePath)) throw Conflict();
        var current = Read();
        if (current.DeviceId != value.DeviceId || current.StorageRevision != value.StorageRevision) throw Conflict();
        var candidate = ProfileEdits.Clone(value);
        candidate.StorageRevision = checked(current.StorageRevision + 1);
        // Fence a removed/replaced account even when the edit comes from the
        // CLI or a backup restore. A stale browser callback or old backup must
        // not reactivate that profile's former credentials.
        foreach (var old in current.Profiles.Where(p => p.VkAccountId.Length > 0 && p.VkAccountId != candidate.Profiles[p.Slot].VkAccountId))
            VkAccountStorage.Retire(directory, VkAccountPolicy.Scope(current, old.Slot));
        Write(candidate);
        value.StorageRevision = candidate.StorageRevision;
        RetireBrowsers(candidate);
    }

    private void RetireBrowsers(ProfileStore value)
    {
        try { BrowserProfileStorage.RetireUnused(directory, value); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Profile directory invalid");
        string path = Path.Combine(directory, "profiles.lock");
        RejectLink(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    private static void RejectLink(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Profile file invalid");
    }
    private ProfileStore Read()
    {
        RejectLink(FilePath);
        using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 1 or > MaxBytes) throw new InvalidDataException("Profile vault size");
        byte[] encrypted = new byte[file.Length];
        file.ReadExactly(encrypted);
        byte[] plain = protection.Unprotect(encrypted);
        try
        {
            if (plain.Length > MaxBytes) throw new InvalidDataException("Profile vault size");
            var value = JsonSerializer.Deserialize<ProfileStore>(plain, Json) ?? throw new InvalidDataException("Profile vault invalid");
            value.Validate();
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    private void Write(ProfileStore value)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (plain.Length > MaxBytes) throw new InvalidDataException("Profile vault size");
            byte[] encrypted = protection.Protect(plain);
            if (encrypted.Length > MaxBytes) throw new InvalidDataException("Profile vault size");
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { file.Write(encrypted); file.Flush(true); }
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static ProfileConflictException Conflict() => new();
}

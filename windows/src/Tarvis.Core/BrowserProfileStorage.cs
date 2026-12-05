namespace Tarvis.Core;

// Cookies belong to a local profile incarnation, never to a slot alone.
// Mutation journals deliberately live outside these removable directories.
public sealed class BrowserProfileStorage(string root, string scope)
{
    public string Folder => Path.Combine(root, "browser", scope);
    private string Pending => Path.Combine(root, "browser-state", scope + ".logout");
    public bool LogoutPending { get { CheckPath(Pending); return File.Exists(Pending); } }
    public void Prepare()
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(scope, "\\A[a-f0-9]{64}\\z")) throw new InvalidDataException();
        CheckPath(Folder); CheckPath(Pending); Directory.CreateDirectory(Folder);
    }
    public void BeginLogout()
    {
        Prepare(); Directory.CreateDirectory(Path.GetDirectoryName(Pending)!);
        using var file = new FileStream(Pending, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        file.WriteByte(1); file.Flush(true);
    }
    public void CompleteLogout() { CheckPath(Pending); File.Delete(Pending); }
    public static string Scope(ProfileStore store, int slot)
    {
        store.Validate();
        var p = store.Profiles[slot];
        if (p.BrowserId.Length == 0) throw new InvalidDataException("Browser owner missing");
        return BrowserInteraction.SessionScope(Guid.Parse(store.DeviceId), slot, p.Binding, p.BrowserId);
    }
    public static void CheckPath(string path)
    {
        for (var node = new DirectoryInfo(Path.GetFullPath(path)); node != null; node = node.Parent)
            if ((File.Exists(node.FullName) || Directory.Exists(node.FullName)) &&
                (File.GetAttributes(node.FullName) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Browser storage unavailable");
    }
    public static void RetireUnused(string root, ProfileStore store)
    {
        var live = store.Profiles.Where(p => p.BrowserId.Length > 0).Select(p => Scope(store, p.Slot)).ToHashSet(StringComparer.Ordinal);
        string directory = Path.Combine(root, "browser");
        CheckPath(directory); if (!Directory.Exists(directory)) return;
        foreach (string folder in Directory.EnumerateDirectories(directory))
        {
            string name = Path.GetFileName(folder);
            if (live.Contains(name) || !System.Text.RegularExpressions.Regex.IsMatch(name, "\\A[a-f0-9]{64}\\z")) continue;
            // Persist retirement first. If files are locked, next open must clear
            // this owner's data; no subsequent profile can inherit the owner ID.
            try
            {
                var storage = new BrowserProfileStorage(root, name); storage.BeginLogout();
                DeleteTree(folder); storage.CompleteLogout();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
    }
    private static void DeleteTree(string path)
    {
        CheckPath(path);
        foreach (string file in Directory.EnumerateFiles(path)) { CheckPath(file); File.Delete(file); }
        foreach (string child in Directory.EnumerateDirectories(path)) DeleteTree(child);
        Directory.Delete(path);
    }
}

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

public interface IUpdatePackageVerifier
{
    Task VerifyAsync(string path, ApplicationUpdate update, CancellationToken token);
}

public sealed class UpdatePackageException(string message) : Exception(message);
public sealed record PendingApplicationUpdate(ApplicationUpdate Update, string Phase, int? InstallerExitCode = null);
public sealed record ApplicationUpdateProgress(long DownloadedBytes, long TotalBytes, string Phase = "downloading")
{
    public int Percent => TotalBytes > 0 ? (int)Math.Clamp(DownloadedBytes * 100 / TotalBytes, 0, 100) : 0;
}

// The journal contains public release metadata only. Neither paths supplied by
// a release nor executable arguments are read from it. Installation is explicit.
public sealed class ApplicationUpdateTransaction(string root, HttpClient http, IUpdatePackageVerifier verifier)
{
    private const string Package = "update-setup.exe", Partial = "download.part", Journal = "journal.json", NextJournal = "journal.new";
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly string root = Path.GetFullPath(root);

    public static bool CanDownload(ApplicationUpdate update, Version installed)
        => update.Version > installed && ValidOrigin(update) && Regex.IsMatch(update.Sha256, @"\A[a-f0-9]{64}\z");

    public static bool ValidOrigin(ApplicationUpdate update)
    {
        if (!update.Release.IsAbsoluteUri || !update.Download.IsAbsoluteUri || !update.IsSetup || update.Bytes is < 1 or > 1024L * 1024 * 1024 ||
            update.Version.Revision != -1 || update.Version.Build < 0 || update.Version.Major is < 1 or > 255 ||
            update.Version.Minor is < 0 or > 255 || update.Version.Build > 65535 ||
            !Regex.IsMatch(update.Label, @"\A(?:beta\.[1-9][0-9]{0,3})?\z")) return false;
        string number = update.Version.ToString(3), suffix = update.Label.Length > 0 ? "-" + update.Label : "";
        string? tag = ApplicationUpdates.ReleaseTag(update);
        return tag != null &&
            update.Download.AbsoluteUri == $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/TARVIS-{number}-x64{suffix}-setup.exe";
    }

    public PendingApplicationUpdate? Recover(Version installed)
    {
        using var lease = Lease();
        var pending = Read();
        if (pending == null) { Delete(Partial); Delete(NextJournal); Delete(Package); return null; }
        if (installed >= pending.Update.Version)
        {
            Delete(Partial); Delete(Package); Delete(NextJournal);
            Write(pending with { Phase = "completed" }); return null;
        }
        if (pending.Phase == "downloading")
        {
            Delete(Partial); Delete(Package);
            pending = pending with { Phase = "download_interrupted" }; Write(pending);
        }
        // A crashed installer is never restarted automatically. Windows
        // Installer owns rollback; the next explicit attempt rechecks the file.
        if (pending.Phase == "installing")
        { pending = pending with { Phase = "install_interrupted" }; Write(pending); }
        if (pending.Phase is "ready" or "install_interrupted" or "restart_required")
        {
            if (!Exists(Package)) throw InvalidJournal();
            return pending;
        }
        return null;
    }

    public void Discard()
    {
        using var lease = Lease();
        foreach (string name in new[] { Partial, Package, NextJournal, Journal }) Delete(name);
    }

    public async Task<PendingApplicationUpdate> DownloadAsync(ApplicationUpdate update, Version installed,
        IProgress<int>? progress = null, CancellationToken token = default, IProgress<ApplicationUpdateProgress>? detail = null)
    {
        if (!CanDownload(update, installed)) throw new UpdatePackageException("Этот выпуск доступен только для ручной установки со страницы релиза.");
        using var lease = Lease();
        var existing = Read();
        if (existing?.Phase is "ready" or "installing" or "install_interrupted" or "restart_required")
            throw new UpdatePackageException("Сначала завершите или удалите ранее скачанное обновление.");
        Delete(Partial); Delete(Package); Delete(NextJournal);
        var pending = new PendingApplicationUpdate(update, "downloading"); Write(pending);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            detail?.Report(new(0, update.Bytes));
            using (var output = new FileStream(PathFor(Partial), FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var response = await UpdateDownload.ResponseAsync(http, update.Download, deadline.Token).ConfigureAwait(false))
            {
                if (response.Content.Headers.ContentLength is { } length && length != update.Bytes ||
                    response.Content.Headers.ContentRange != null || response.Content.Headers.ContentEncoding.Count > 0)
                    throw new UpdatePackageException("Размер или формат скачиваемого установщика не соответствует выпуску.");
                await using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                byte[] buffer = new byte[65536]; long total = 0; int last = -1, count;
                while ((count = await input.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
                {
                    total += count;
                    if (total > update.Bytes) throw new UpdatePackageException("Размер установщика превышает указанный в выпуске.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token).ConfigureAwait(false);
                    int percent = (int)(total * 100 / update.Bytes);
                    if (percent != last) { last = percent; progress?.Report(percent); detail?.Report(new(total, update.Bytes)); }
                }
                if (total != update.Bytes || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(update.Sha256)))
                    throw new UpdatePackageException("Проверка целостности установщика не пройдена. Повторите скачивание позже.");
                output.Flush(true);
            }
            File.Move(PathFor(Partial), PathFor(Package));
            detail?.Report(new(update.Bytes, update.Bytes, "verifying"));
            using (var locked = OpenPackage(update))
                await verifier.VerifyAsync(PathFor(Package), update, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            pending = pending with { Phase = "ready" }; Write(pending); return pending;
        }
        catch
        {
            Delete(Partial); Delete(Package); Write(pending with { Phase = "download_failed" }); throw;
        }
    }

    public async Task<int> InstallAsync(Version installed, Func<string, Task<int>> runInstaller, CancellationToken token = default)
    {
        using var lease = Lease();
        var pending = Read() ?? throw InvalidJournal();
        if (pending.Phase is not ("ready" or "install_interrupted") || !CanDownload(pending.Update, installed))
            throw new UpdatePackageException("Обновление нельзя запустить. Снова проверьте доступные выпуски.");
        // Deny writes and deletion throughout verification and installer execution.
        using var locked = OpenPackage(pending.Update);
        await verifier.VerifyAsync(PathFor(Package), pending.Update, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Write(pending with { Phase = "installing", InstallerExitCode = null });
        int result;
        try { result = await runInstaller(PathFor(Package)).ConfigureAwait(false); }
        catch { Write(pending with { Phase = "ready" }); throw; }
        // No cancellation/kill after launch: MSI must finish its transaction.
        Write(pending with { Phase = result is 0 or 3010 ? "restart_required" : "ready", InstallerExitCode = result });
        return result;
    }

    private FileStream OpenPackage(ApplicationUpdate update)
    {
        CheckPath(PathFor(Package));
        var file = new FileStream(PathFor(Package), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length != update.Bytes || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(update.Sha256)))
                throw new UpdatePackageException("Скачанный установщик изменён. Удалите его и повторите скачивание.");
            file.Position = 0; return file;
        }
        catch { file.Dispose(); throw; }
    }
    private PendingApplicationUpdate? Read()
    {
        if (!Exists(Journal)) return null;
        try
        {
            using var stream = new FileStream(PathFor(Journal), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 32768) throw InvalidJournal();
            var pending = JsonSerializer.Deserialize<PendingApplicationUpdate>(stream, Json) ?? throw InvalidJournal();
            if (!CanDownload(pending.Update, new Version(0, 0, 0)) || pending.Phase is not
                ("downloading" or "download_failed" or "download_interrupted" or "ready" or "installing" or "install_interrupted" or "restart_required" or "completed"))
                throw InvalidJournal();
            return pending;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NullReferenceException or InvalidOperationException)
        { throw InvalidJournal(); }
    }
    private void Write(PendingApplicationUpdate pending)
    {
        Delete(NextJournal);
        using (var output = new FileStream(PathFor(NextJournal), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(output, pending, Json); output.Flush(true); }
        CheckPath(PathFor(Journal));
        File.Move(PathFor(NextJournal), PathFor(Journal), true);
    }
    private FileStream Lease()
    {
        // The Windows adapter creates this root with an owner-only ACL first.
        Directory.CreateDirectory(root);
        for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent) CheckPath(directory.FullName);
        CheckPath(PathFor("transaction.lock"));
        try { return new FileStream(PathFor("transaction.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new UpdatePackageException("Обновлением уже занимается другое окно приложения. Дождитесь завершения."); }
    }
    private string PathFor(string name) => Path.Combine(root, name);
    private bool Exists(string name) { CheckPath(PathFor(name)); return File.Exists(PathFor(name)); }
    private void Delete(string name) { CheckPath(PathFor(name)); File.Delete(PathFor(name)); }
    private static void CheckPath(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new UpdatePackageException("Папка обновления содержит перенаправление. Установка заблокирована.");
    }
    private static UpdatePackageException InvalidJournal() => new("Состояние скачанного обновления повреждено. Удалите скачанный пакет в настройках и проверьте выпуски снова.");
}

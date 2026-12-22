using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Tarvis.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // No arbitrary file, MSI property or executable can be supplied to this installer.
        if (args.Length > 0)
        {
            if (args.Length != 1 || args[0] is not ("--install" or "--repair" or "--uninstall")) return 87;
            if (args[0] == "--install" && IsApplicationUpdate())
            {
                using var window = new SetupWindow(startUpdate: true);
                Application.Run(window);
                return window.ResultCode;
            }
            try { return Package.RunAsync(args[0][2..]).GetAwaiter().GetResult(); }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return 1602; }
            catch (SetupFailure e) { return e.ExitCode; }
            catch { return 1603; }
        }
        Application.Run(new SetupWindow());
        return 0;
    }

    private static bool IsApplicationUpdate()
    {
        if (!Environment.UserInteractive) return false;
        // The app starts its verified cached package with --install. The setup
        // window must keep reporting progress after the app exits for maintenance.
        string fromApplication = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tarvis", "updates", "update-setup.exe");
        return string.Equals(Environment.ProcessPath, fromApplication, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class Package
{
    private static readonly string InstallDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TARVIS");
    internal static readonly string InstalledExe = Path.Combine(InstallDirectory, "app", "Tarvis.App.exe");
    internal static SetupVersionInfo InstallationVersion
    {
        get
        {
            string? product = FindInstalledProduct();
            return SetupVersionInfo.Compare(product != null, product == null ? null : ReadInstalledVersion(product),
                typeof(Package).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version);
        }
    }

    private static string? ReadInstalledVersion(string product)
    {
        var version = new StringBuilder(40);
        uint length = (uint)version.Capacity;
        return MsiGetProductInfoW(product, "VersionString", version, ref length) == 0 ? version.ToString() : null;
    }

    internal static bool CanRepair
    {
        get
        {
            // Only the registered product bound to this exact embedded MSI can be repaired.
            try
            {
                return Guid.TryParse(InstalledProduct(), out var installed) &&
                    Guid.TryParse(Metadata("PackageProductCode"), out var bundled) && installed == bundled;
            }
            catch (InvalidOperationException) { return false; }
        }
    }
    internal static string Version => typeof(Package).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    internal static bool OfflineWebView => typeof(Package).Assembly.GetManifestResourceNames().Contains("Tarvis.Setup.WebView2.exe");

    internal static string UserSid()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tarvis");
        var saved = key?.GetValue("AuthorizedUserSid");
        string value = saved is null ? WindowsIdentity.GetCurrent().User!.Value : saved as string ?? "";
        if (!Regex.IsMatch(value, @"^S-1-5-21-(\d+-){3}\d+$") || !new SecurityIdentifier(value).IsAccountSid())
            throw new InvalidOperationException("Не удалось определить пользовательскую учётную запись для службы.");
        return value;
    }

    internal static async Task<int> RunAsync(string operation, Action<SetupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (operation is not ("install" or "repair" or "uninstall")) throw new ArgumentException(nameof(operation));
        string sid = UserSid(); // Captured before UAC, even when another administrator approves elevation.
        if (operation == "repair" && !CanRepair) return 1605;
        if (operation != "uninstall") SetupWorkflow.Validate(WindowsRequirements.Inspect(sid));
        string directory = Path.Combine(Path.GetTempPath(), "Tarvis-setup-" + Guid.NewGuid().ToString("N"));
        var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
        foreach (var principal in new[] { new SecurityIdentifier(sid), WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }.DistinctBy(x => x.Value))
            security.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(directory).Create(security);
        try
        {
            using var folder = LockDirectory(directory);
            Action<SetupProgress> report = progress ?? (_ => { });
            return await SetupWorkflow.RunAsync(operation, new Operations(directory, sid, report, cancellationToken), text => report(new(text)));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Metadata(string key) => typeof(Package).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == key).Value!;

    private static async Task<FileStream> ExtractAsync(string resource, string destination, string hash)
    {
        using (var source = typeof(Package).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidDataException())
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { await source.CopyToAsync(output); output.Flush(true); }
        var locked = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(locked), Convert.FromHexString(hash)))
                throw new SetupFailure(1603, "Проверка встроенного установочного пакета не пройдена. Получите установщик TARVIS заново.");
            return locked;
        }
        catch { locked.Dispose(); throw; }
    }

    private sealed class Operations(string directory, string sid, Action<SetupProgress> progress, CancellationToken cancellationToken) : ISetupOperations
    {
        public SetupRequirements Inspect() => WindowsRequirements.Inspect(sid);
        public string? ReadWebViewVersion() => WindowsRequirements.WebViewVersion(sid);
        public async Task<int> InstallWebViewAsync()
        {
            string path = Path.Combine(directory, "MicrosoftEdgeWebView2RuntimeInstallerX64.exe");
            using var manifest = typeof(Package).Assembly.GetManifestResourceStream("Tarvis.Setup.WebView2.json")!;
            var artifact = WebViewArtifact.Read(manifest);
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            // SHA-256 закреплён после проверки официального источника и подписи Microsoft.
            // Файл и каталог остаются заблокированы от записи/переименования до выхода процесса.
            if (OfflineWebView) progress(new("Подготавливаем WebView2 из установщика…"));
            using var locked = OfflineWebView ? await ExtractAsync("Tarvis.Setup.WebView2.exe", path, artifact.Sha256) :
                await WebViewDownload.FetchAsync(client, artifact, path, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            progress(new("Устанавливаем WebView2. Подтвердите запрос прав администратора…"));
            var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", WorkingDirectory = directory };
            start.ArgumentList.Add("/silent"); start.ArgumentList.Add("/install");
            int code = await RunProcessAsync(start);
            if (code is 0 or 3010)
                for (int attempt = 0; attempt < 20 && !SetupWorkflow.HasWebView(ReadWebViewVersion()); attempt++) await Task.Delay(500);
            return code;
        }
        public async Task<int> RunApplicationInstallerAsync(string operation)
        {
            string log = Path.Combine(directory, "msi.log");
            try
            {
                if (operation == "uninstall")
                {
                    int removal = await StartInstallerAsync("/x", InstalledProduct(), sid, log);
                    ExplainMsiFailure(removal, log);
                    return removal;
                }
                // SecureRepair resolves the original package name. Keep new EXE
                // installations compatible with the matching standalone MSI.
                string packageName = operation == "repair" ? InstalledPackageName() :
                    SetupWorkflow.ValidatePackageName(Metadata("PackageFileName"));
                string path = Path.Combine(directory, packageName);
                using var locked = await ExtractAsync("Tarvis.Setup.Package.msi", path, Metadata("PackageSha256"));
                int result = await StartInstallerAsync(operation == "repair" ? "/fvamus" : "/i", path, sid, log);
                ExplainMsiFailure(result, log);
                return result;
            }
            finally { KeepInstallerLog(log, operation); }
        }
        public async Task VerifyApplicationAsync()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (WindowsRequirements.Service("Tarvis.Service").Running) break;
                await Task.Delay(500);
            }
            if (!WindowsRequirements.Service("Tarvis.Service").Running)
                throw new SetupFailure(1603, "Файлы установлены, но служба TARVIS не запустилась. Проверьте ограничения Windows и выберите «Восстановить». Личные профили сохранены.");
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tarvis");
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tarvis.Service");
            string dll = Path.Combine(Path.GetDirectoryName(InstalledExe)!, "..", "service", "wintun.dll");
            if (policy?.GetValue("AuthorizedUserSid") as string != sid || service?.GetValue("ServiceSidType") is not int serviceSid || serviceSid != 1 ||
                !File.Exists(InstalledExe) || FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion != typeof(Package).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version || !File.Exists(dll))
                throw new SetupFailure(1603, "Установка завершилась, но проверка файлов или разрешений службы TARVIS не пройдена. Выберите «Восстановить».");
            using var driver = new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(driver), Convert.FromHexString(Metadata("WintunSha256"))))
                throw new SetupFailure(1603, "Файл Wintun отсутствует или повреждён. Выберите «Восстановить» для восстановления сетевого компонента.");
        }
    }

    private const string UpgradeCode = "{3E163CE5-61FC-4557-94AB-7A1829D7BEBB}";

    private static string? FindInstalledProduct()
    {
        var product = new StringBuilder(39);
        return MsiEnumRelatedProducts(UpgradeCode, 0, 0, product) == 0 &&
            Guid.TryParseExact(product.ToString(), "B", out _) ? product.ToString() : null;
    }

    private static string InstalledProduct()
    {
        string product = FindInstalledProduct() ??
            throw new InvalidOperationException("Установленная версия TARVIS не найдена.");
        var another = new StringBuilder(39);
        if (MsiEnumRelatedProducts(UpgradeCode, 0, 1, another) != 259)
            throw new InvalidOperationException("Найдено несколько установленных версий TARVIS. Используйте параметры Windows для удаления.");
        return product;
    }

    private static string InstalledPackageName()
    {
        string product = InstalledProduct();
        uint length = 0;
        if (MsiSourceListGetInfoW(product, null, 4, 0, "PackageName", null, ref length) != 0 || length is 0 or > 128)
            throw new SetupFailure(1603, "Не удалось прочитать сведения об установленном MSI. Восстановите установочные данные TARVIS в параметрах Windows.");
        var name = new StringBuilder((int)length + 1); length++;
        if (MsiSourceListGetInfoW(product, null, 4, 0, "PackageName", name, ref length) != 0)
            throw new SetupFailure(1603, "Не удалось прочитать сведения об установленном MSI. Повторите восстановление после завершения других установок.");
        return SetupWorkflow.ValidatePackageName(name.ToString());
    }

    private static void ExplainMsiFailure(int exitCode, string log)
    {
        if (exitCode != 1603) return;
        const string busy = "TARVIS_FILES_IN_USE: ";
        const string window = "TARVIS_FILES_WINDOW: ";
        const string conflict = "TARVIS_INSTALL_DIRECTORY_BLOCKED: ";
        string? owners = null;
        string? blockedPath = null;
        bool heldByService = false, desktopBusy = false;
        var windows = new List<InstallerWindowOwner>();
        try
        {
            foreach (string line in File.ReadLines(log))
            {
                if (line.Contains("TARVIS_DESKTOP_BUSY", StringComparison.Ordinal)) desktopBusy = true;
                if (line.Contains("TARVIS_FILES_SERVICE_BLOCKED", StringComparison.Ordinal)) heldByService = true;
                int position = line.IndexOf(busy, StringComparison.Ordinal);
                if (position >= 0) owners = line[(position + busy.Length)..].Trim();
                position = line.IndexOf(conflict, StringComparison.Ordinal);
                if (position >= 0) blockedPath = line[(position + conflict.Length)..].Trim();
                position = line.IndexOf(window, StringComparison.Ordinal);
                if (position < 0) continue;
                string[] parts = line[(position + window.Length)..].Trim().Split(' ');
                if (parts.Length == 2 && int.TryParse(parts[0], out int id) && id > 0 &&
                    long.TryParse(parts[1], out long started) && started > 0)
                    windows.Add(new(id, started));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (desktopBusy)
            throw new SetupFailure(exitCode, "Не удалось завершить TARVIS. Сохраните несохранённые изменения, выйдите из приложения через меню у часов и нажмите «Повторить».");
        if (!string.IsNullOrEmpty(owners)) throw new SetupFilesBusy(exitCode, owners, windows, heldByService);
        if (!string.IsNullOrEmpty(blockedPath))
            throw new SetupFailure(exitCode, $"Не удаётся безопасно использовать путь «{blockedPath}». Если там остался файл прежней установки, сохраните его в другой папке и нажмите «Повторить».");
    }

    private static void KeepInstallerLog(string log, string operation)
    {
        try
        {
            if (!File.Exists(log)) return;
            string diagnostics = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tarvis", "Diagnostics", "Installer");
            Directory.CreateDirectory(diagnostics);
            string filename = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{operation}-{Guid.NewGuid():N}.log";
            File.Copy(log, Path.Combine(diagnostics, filename));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<int> StartInstallerAsync(string command, string target, string sid, string log)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"))
        {
            UseShellExecute = true, Verb = "runas",
            Arguments = $"{command} \"{target}\" /passive /norestart /L*V \"{log}\" TARVISUSERSID={sid}"
        };
        return await RunProcessAsync(start);
    }

    private static async Task<int> RunProcessAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new SetupFailure(1603, "Не удалось запустить установщик.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            throw new SetupFailure(1618, "Установщик не завершился за 10 минут и может продолжать работу. Дождитесь его завершения перед новой попыткой. Автоматический повтор не запускается.");
        }
        return process.ExitCode;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetProductInfoW(string product, string property, StringBuilder value, ref uint length);

    [DllImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder product);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiSourceListGetInfoW(string product, string? userSid, uint context, uint options,
        string property, StringBuilder? value, ref uint length);

    private static Microsoft.Win32.SafeHandles.SafeFileHandle LockDirectory(string path)
    {
        var handle = CreateFile(path, 0x80000000, 1, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        return handle;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}

internal readonly record struct InstallerWindowOwner(int ProcessId, long Started);

internal sealed class SetupFilesBusy(int code, string owners, IReadOnlyList<InstallerWindowOwner> windows, bool heldByService)
    : SetupFailure(code, $"Файлы TARVIS ещё используют:\n{owners}\n" + (heldByService
        ? "Дождитесь завершения работы службы с этими файлами и нажмите «Повторить»."
        : "Повторите действие, когда файлы освободятся."))
{
    internal bool RequestWindowClose(bool close)
    {
        using var setup = Process.GetCurrentProcess();
        int sessionId = setup.SessionId;
        bool found = false;
        foreach (InstallerWindowOwner owner in windows.Distinct())
        {
            try
            {
                using var process = Process.GetProcessById(owner.ProcessId);
                if (process.SessionId != sessionId ||
                    process.StartTime.ToFileTimeUtc() != owner.Started || process.MainWindowHandle == IntPtr.Zero)
                    continue;
                if (!close) return true;
                found |= process.CloseMainWindow();
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
        }
        return found;
    }
}

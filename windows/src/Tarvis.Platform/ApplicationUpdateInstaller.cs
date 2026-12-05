using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Tarvis.Core;

namespace Tarvis.Platform;

public sealed class ApplicationUpdateInstaller : IUpdatePackageVerifier
{
    private readonly byte[][] publishers;
    public bool IsConfigured => publishers.Length > 0 || UpdateSigningKeys.PublicKeys.Count > 0;
    public bool CanVerify(ApplicationUpdate update) => update.SignedManifest.Length > 0 || publishers.Length > 0;
    public ApplicationUpdateInstaller(IEnumerable<string> publisherCertificateSha256)
    {
        string[] pins = publisherCertificateSha256.ToArray();
        if (pins.Length > 4 || pins.Any(x => x.Length != 64 || !x.All(Uri.IsHexDigit)))
            throw new ArgumentException("Некорректный отпечаток сертификата обновлений.");
        publishers = pins.Select(Convert.FromHexString).ToArray();
    }

    public Task VerifyAsync(string path, ApplicationUpdate update, CancellationToken token)
    {
        if (!IsConfigured) throw new UpdatePackageException("Для этой сборки не настроена проверка издателя обновлений. Откройте страницу релиза.");
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (update.SignedManifest.Length > 0)
                new SignedManifestUpdateVerifier().VerifyAsync(path, update, token).GetAwaiter().GetResult();
            else
            {
                if (publishers.Length == 0) throw new UpdatePackageException("В выпуске нет проверенного описания обновления. Откройте официальную страницу релиза.");
                byte[] publisher = VerifySigner(path, file);
                if (!publishers.Any(pin => CryptographicOperations.FixedTimeEquals(pin, publisher)))
                    throw new UpdatePackageException("Установщик подписан другим издателем. Установка заблокирована.");
            }
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart != update.Version.Major || info.FileMinorPart != update.Version.Minor ||
                info.FileBuildPart != update.Version.Build || info.FilePrivatePart != 0 ||
                info.ProductVersion != update.DisplayVersion || info.ProductName != "TARVIS" || info.CompanyName != "Ivan4537")
                throw new UpdatePackageException("Установщик не соответствует выбранной версии TARVIS.");
            token.ThrowIfCancellationRequested();
        }, token);
    }

    public static string PrepareDirectory()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis", "updates");
        return ProtectDirectory(directory);
    }
    private static string ProtectDirectory(string directory)
    {
        for (var parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UpdatePackageException("Папка обновления содержит перенаправление. Установка заблокирована.");
        using var user = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var info = new DirectoryInfo(directory);
        if (info.Exists) info.SetAccessControl(security); else info.Create(security);
        return directory;
    }

    public static async Task<int> RunAsync(string path)
    {
        // The signed standalone installer captures the original SID and asks
        // for UAC itself. No URL, MSI property or arbitrary command is accepted.
        var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        start.ArgumentList.Add("--install");
        using var process = Process.Start(start) ?? throw new UpdatePackageException("Не удалось запустить установщик.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    // Trust and the leaf certificate come from the SAME WinVerifyTrust state,
    // not from an unrelated PKCS#7 certificate or a display-name comparison.
    private static byte[] VerifySigner(string path, FileStream file)
    {
        Guid action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var subject = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path, Handle = file.SafeFileHandle.DangerousGetHandle() };
        IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        Marshal.StructureToPtr(subject, memory, false);
        var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, RevocationChecks = 1,
            UnionChoice = 1, File = memory, StateAction = 1, ProviderFlags = 0x2080 };
        try
        {
            // Zero alone is success. Unknown/revoked/expired/untrusted signatures
            // are rejected. Revocation excludes the root; timestamp policy is OS-owned.
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0)
                throw new UpdatePackageException("Windows не подтвердила подпись установщика. Проверьте интернет и повторите позже.");
            IntPtr provider = WTHelperProvDataFromStateData(data.State);
            IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            if (signer == IntPtr.Zero) throw InvalidSigner();
            var chain = Marshal.PtrToStructure<ProviderSignerPrefix>(signer);
            if (chain.Certificates == IntPtr.Zero || chain.CertificateCount == 0) throw InvalidSigner();
            var cert = Marshal.PtrToStructure<ProviderCertificatePrefix>(chain.Certificates);
            if (cert.Context == IntPtr.Zero) throw InvalidSigner();
            var context = Marshal.PtrToStructure<CertificateContextPrefix>(cert.Context);
            if (context.Encoded == IntPtr.Zero || context.Bytes is < 1 or > 65536) throw InvalidSigner();
            byte[] encoded = new byte[context.Bytes]; Marshal.Copy(context.Encoded, encoded, 0, encoded.Length);
            return SHA256.HashData(encoded);
        }
        finally
        {
            data.StateAction = 2; WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            Marshal.DestroyStructure<TrustFile>(memory); Marshal.FreeHGlobal(memory);
        }
    }
    private static UpdatePackageException InvalidSigner() => new("Не удалось определить проверенного издателя установщика.");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, KnownSubject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size; public IntPtr Policy, Client; public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File; public uint StateAction; public IntPtr State, Url; public uint ProviderFlags, UiContext; public IntPtr SignatureSettings;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderSignerPrefix { public uint Size, TimeLow, TimeHigh, CertificateCount; public IntPtr Certificates; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificatePrefix { public uint Size; public IntPtr Context; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateContextPrefix { public uint Encoding; public IntPtr Encoded; public uint Bytes; }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);
}

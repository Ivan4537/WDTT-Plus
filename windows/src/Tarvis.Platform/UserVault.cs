using System.Security.Cryptography;
using Tarvis.Core;

namespace Tarvis.Platform;

// Entire profile document is protected, so no future secret field can accidentally
// be added to a plaintext settings file. Service receives only the active runtime.
public sealed class UserVault : IProfileVault
{
    private readonly ProfileRepository repository = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis"), new DpapiProtection());
    public ProfileStore Load() => repository.Load();
    public void Save(ProfileStore value) => repository.Save(value);

    private sealed class DpapiProtection : IProfileProtection
    {
        private static readonly byte[] Entropy = "Tarvis.ProfileVault.v1"u8.ToArray();
        public byte[] Protect(byte[] plaintext) => ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
        public byte[] Unprotect(byte[] ciphertext) => ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
    }
}

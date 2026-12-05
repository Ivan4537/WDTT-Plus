using System.Security.Cryptography;
using Tarvis.Core;

namespace Tarvis.Platform;

// Device ID, profile slot and a dedicated account ID isolate each owner.
// Copies and a replacement in the same slot never inherit the account ID.
public sealed class VkAccounts : IAsyncDisposable
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis");
    private readonly Dictionary<string, VkAccountRuntime> actors = [];
    public VkAccountRuntime Get(ProfileStore store, int slot)
    {
        string scope = VkAccountPolicy.Scope(store, slot);
        if (!actors.TryGetValue(scope, out var actor))
        {
            var storage = new VkAccountStorage(Root, scope, new Protection(scope));
            try { actor = new VkAccountRuntime(storage, new VkAccountNetwork()); actors.Add(scope, actor); }
            catch { storage.Dispose(); throw; }
        }
        return actor;
    }
    // Diagnostics inspect an already loaded view only. They must not open a
    // session, download an avatar, refresh access or contact the provider.
    public VkAccountView? LoadedView(ProfileStore store, int slot)
    {
        if (store.Profiles[slot].VkAccountId.Length == 0) return null;
        return actors.GetValueOrDefault(VkAccountPolicy.Scope(store, slot))?.View;
    }
    public async Task RetireAsync(ProfileStore store)
    {
        var current = store.Profiles.Where(p => p.VkAccountId.Length > 0).Select(p => VkAccountPolicy.Scope(store, p.Slot)).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in actors.Where(p => !current.Contains(p.Key)).ToArray())
        {
            pair.Value.BeginLogout(); await pair.Value.FinishLogoutAsync(); await pair.Value.DisposeAsync(); actors.Remove(pair.Key);
        }
    }
    public async ValueTask DisposeAsync()
    { foreach (var actor in actors.Values) await actor.DisposeAsync(); actors.Clear(); }
    private sealed class Protection(string scope) : IProfileProtection
    {
        private readonly byte[] entropy = System.Text.Encoding.UTF8.GetBytes("Tarvis.VkAccount.v1:" + scope);
        public byte[] Protect(byte[] plaintext) => ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);
        public byte[] Unprotect(byte[] ciphertext) => ProtectedData.Unprotect(ciphertext, entropy, DataProtectionScope.CurrentUser);
    }
}

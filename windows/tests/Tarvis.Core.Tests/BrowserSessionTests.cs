using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class BrowserSessionTests : IDisposable
{
    [Fact]
    public void PreparationFailureIsTerminalUntilExplicitRestartAndNeverUnlocksStartedWork()
    {
        var state = new BrowserSession(); state.Fail();
        Assert.True(state.Failed); Assert.True(state.CanFallback);
        state.RestartPreparation(); Assert.False(state.Failed);
        state.Lock(); state.Fail(); Assert.False(state.CanFallback);
        Assert.Throws<InvalidOperationException>(state.RestartPreparation);
        state.Close(); Assert.Throws<InvalidOperationException>(state.RestartPreparation);
    }
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private static ProfileStore Store()
    {
        var store = new ProfileStore();
        foreach (var p in store.Profiles) p.BrowserId = Guid.NewGuid().ToString("D");
        return store;
    }
    [Fact]
    public void ScopeSurvivesSettingsAndVaultReloadButNeverCopyClearOrImport()
    {
        var store = Store(); string original = BrowserProfileStorage.Scope(store, 0);
        var reloaded = ProfileEdits.Clone(store); reloaded.Profiles[0].Workers = 18;
        Assert.Equal(original, BrowserProfileStorage.Scope(reloaded, 0));
        Assert.NotEqual(original, BrowserProfileStorage.Scope(store, 1));
        Assert.Equal("", ProfileEdits.Copy(store, 0, 1).Profiles[1].BrowserId);
        Assert.Equal("", ProfileEdits.Clear(store, 0).Profiles[0].BrowserId);
        Assert.Equal("", ProfileEdits.ImportConnection(store, 0, new()).Profiles[0].BrowserId);
        Assert.Equal(original, BrowserProfileStorage.Scope(store, 0));
        var changed = ProfileEdits.Clone(store).Profiles[0]; changed.Connection.Host = "replacement.example.org";
        Assert.Equal("", ProfileEdits.Replace(store, changed).Profiles[0].BrowserId);
        store.Profiles[0].Binding = new string('b', 32);
        Assert.NotEqual(original, BrowserProfileStorage.Scope(store, 0));
    }
    [Fact]
    public void InterruptedLogoutRemainsPendingForOnlyItsOwnerAndPreservesRequestJournal()
    {
        var store = Store();
        var first = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 0));
        var second = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 1));
        first.Prepare(); second.Prepare();
        File.WriteAllText(Path.Combine(second.Folder, "cookie"), "synthetic");
        string journal = Path.Combine(root, "browser-requests");
        BrowserSession.ClaimRequest(journal, "context", new string('a', 24));
        first.BeginLogout();
        Assert.True(new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 0)).LogoutPending);
        Assert.False(second.LogoutPending);
        first.CompleteLogout(); Assert.False(first.LogoutPending);
        Assert.Single(Directory.GetFiles(journal));
        Assert.Equal("synthetic", File.ReadAllText(Path.Combine(second.Folder, "cookie")));
        Assert.Throws<ProfileEditException>(() => BrowserSession.ClaimRequest(journal, "context", new string('a', 24)));
    }
    [Fact]
    public void RetiredOwnerIsDeletedWithoutTouchingOtherProfileOrLedger()
    {
        var store = Store(); var first = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 0));
        var second = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 1)); first.Prepare(); second.Prepare();
        File.WriteAllText(Path.Combine(first.Folder, "cookie"), "synthetic");
        File.WriteAllText(Path.Combine(second.Folder, "cookie"), "synthetic");
        string journal = Path.Combine(root, "browser-requests"); BrowserSession.ClaimRequest(journal, "context", new string('a', 24));
        store.Profiles[0].BrowserId = "";
        BrowserProfileStorage.RetireUnused(root, store);
        Assert.False(Directory.Exists(first.Folder)); Assert.True(File.Exists(Path.Combine(second.Folder, "cookie")));
        Assert.Single(Directory.GetFiles(journal));
    }
    [Fact]
    public void CleanupNeverFollowsDirectoryLinksOutsideBrowserStorage()
    {
        if (OperatingSystem.IsWindows()) return;
        var store = Store(); var storage = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(store, 0));
        string outside = Path.Combine(root, "outside"); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep"), "synthetic");
        Directory.CreateDirectory(Path.GetDirectoryName(storage.Folder)!);
        Directory.CreateSymbolicLink(storage.Folder, outside);
        Assert.Throws<InvalidDataException>(() => storage.Prepare());
        Assert.Equal("synthetic", File.ReadAllText(Path.Combine(outside, "keep")));
        Directory.Delete(storage.Folder);
    }
    [Fact]
    public void StaleOrForeignMessageCannotUnlockSessionOrAuthorizeFallback()
    {
        var session = new BrowserSession(); const string page = "https://wdttplus.ru/opaque/";
        Assert.True(session.Accepts(page + "?key=opaque", page, "context", "context", "nonce", "nonce"));
        Assert.False(session.Accepts("https://evil.invalid/opaque/", page, "context", "context", "nonce", "nonce"));
        Assert.False(session.Accepts(page, page, "other", "context", "nonce", "nonce"));
        Assert.False(session.Accepts(page, page, "context", "context", "old", "nonce"));
        session.Verify(true); Assert.False(session.CanFallback);
        session.Verify(false); Assert.True(session.CanFallback);
        session.Lock(); session.Verify(false); Assert.False(session.CanFallback);
        session.Close(); Assert.False(session.Accepts(page, page, "context", "context", "nonce", "nonce"));
    }
    [Fact]
    public async Task LostResponseCannotReplayResourceEvenAfterReopeningWindow()
    {
        var handler = new LostResponse(); var resource = new RemoteBrowserResource
        { Url = "https://wdttplus.ru/opaque", Target = "https://api.vk.ru/method/opaque", Once = true };
        using (var client = new BrowserResourceClient(root, handler))
            await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(resource, "context", new string('a', 32), [1], default));
        using (var client = new BrowserResourceClient(root, handler))
            await Assert.ThrowsAsync<ProfileEditException>(() => client.SendAsync(resource, "context", new string('a', 32), [1], default));
        Assert.Equal(1, handler.Calls);
    }
    private sealed class LostResponse : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; throw new HttpRequestException(); }
    }
    [Fact]
    public void EncryptedExchangeBindsResponseToRequestAndRejectsTampering()
    {
        using var server = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] body = Encoding.UTF8.GetBytes("{\"opaque\":\"synthetic\"}");
        using var exchange = new ProtectedBrowserExchange(body, server.ExportSubjectPublicKeyInfo());
        using var other = new ProtectedBrowserExchange([1], server.ExportSubjectPublicKeyInfo());
        using var envelope = JsonDocument.Parse(exchange.Request);
        var e = envelope.RootElement;
        using var peer = ECDiffieHellman.Create(); peer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(e.GetProperty("e").GetString()!), out _);
        byte[] key = SHA256.HashData(server.DeriveRawSecretAgreement(peer.PublicKey).Concat(Encoding.UTF8.GetBytes("wdtt-native-e2e-v1")).ToArray());
        byte[] cipher = Convert.FromBase64String(e.GetProperty("c").GetString()!); byte[] plain = new byte[cipher.Length - 16];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(Convert.FromBase64String(e.GetProperty("n").GetString()!), cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length), plain, Encoding.UTF8.GetBytes("wdtt-native-e2e-v1:request"));
        Assert.Equal(body, plain);
        byte[] nonce = RandomNumberGenerator.GetBytes(12), answer = Encoding.UTF8.GetBytes("{\"value\":true}"), encrypted = new byte[answer.Length], tag = new byte[16];
        aes.Encrypt(nonce, answer, encrypted, tag, Encoding.UTF8.GetBytes("wdtt-native-e2e-v1:response:").Concat(SHA256.HashData(body)).ToArray());
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(new { n = Convert.ToBase64String(nonce), c = Convert.ToBase64String(encrypted.Concat(tag).ToArray()) });
        Assert.Equal(answer, exchange.Response(response));
        Assert.Throws<AuthenticationTagMismatchException>(() => other.Response(response));
        tag[0] ^= 1;
        response = JsonSerializer.SerializeToUtf8Bytes(new { n = Convert.ToBase64String(nonce), c = Convert.ToBase64String(encrypted.Concat(tag).ToArray()) });
        Assert.Throws<AuthenticationTagMismatchException>(() => exchange.Response(response));
    }
}

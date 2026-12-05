using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public enum BrowserOutcome { Closed, Complete, SafeFallback, Stopped }

public sealed class BrowserSession
{
    public static string BridgeScript(string source, string context, string nonce) => """
        (() => {
          const settings = __WDTT_SETTINGS__;
          if (location.protocol !== 'https:' || location.origin + location.pathname !== settings.source || window.WDTTWindow) return;
          const pending = new Map();
          window.chrome.webview.addEventListener('message', event => {
            const m = event.data;
            if (!m || m.context !== settings.context || m.nonce !== settings.nonce) return;
            if (m.kind === 'captcha' && typeof m.pending === 'boolean') {
              window.__wdttCaptchaPending = m.pending; window.__wdttCaptchaHeartbeat = Date.now(); return;
            }
            if (!pending.has(m.reply)) return;
            const item = pending.get(m.reply); pending.delete(m.reply); clearTimeout(item.timer);
            m.error ? item.reject(new Error('Операция окна остановлена.')) : item.resolve(m.value);
          });
          const request = (method, value = {}) => new Promise((resolve, reject) => {
            if (pending.size >= 16) return reject(new Error('Окно занято.'));
            const id = Array.from(crypto.getRandomValues(new Uint8Array(16)), v => v.toString(16).padStart(2, '0')).join('');
            const timer = setTimeout(() => { pending.delete(id); reject(new Error('Время ожидания истекло.')); }, 180000);
            pending.set(id, {resolve, reject, timer});
            window.chrome.webview.postMessage({context: settings.context, nonce: settings.nonce, id, method, value});
          });
          Object.defineProperty(window, 'WDTTWindow', {value: Object.freeze({request}), writable: false});
          // A bootstrap script failure happens before the runtime can report
          // its phase. Report only the failure kind, never its capability URL.
          window.addEventListener('error', event => {
            if (event.target && event.target.tagName === 'SCRIPT')
              void request('failed', {reason: 'script'}).catch(() => {});
          }, true);
          window.addEventListener('pagehide', () => { for (const item of pending.values()) { clearTimeout(item.timer); item.reject(new Error('Окно закрыто.')); } pending.clear(); }, {once:true});
        })();
        """.Replace("__WDTT_SETTINGS__", JsonSerializer.Serialize(new { source, context, nonce }));
    public static string ChallengeScript(string url, string nonce) => """
        (() => {
          const settings = __WDTT_SETTINGS__;
          if (location.origin + location.pathname !== settings.source || !/captcha|not_robot/i.test(location.pathname)) return;
          const emit = json => {
            const proof = json && json.response && json.response.success_token;
            if (typeof proof === 'string' && /^[A-Za-z0-9._~+/=-]{1,8192}$/.test(proof))
              window.chrome.webview.postMessage({nonce: settings.nonce, proof});
          };
          const check = raw => {
            try { const u = new URL(raw, location.href); return u.protocol === 'https:' && !u.port && /^(id|api)\.vk\.(ru|com)$/.test(u.hostname) && u.pathname.endsWith('/captchaNotRobot.check'); }
            catch (_) { return false; }
          };
          const original = window.fetch;
          if (original) window.fetch = function(input) {
            const result = original.apply(this, arguments);
            if (check(typeof input === 'string' ? input : input && input.url)) result.then(r => r.clone().json().then(emit).catch(() => {})).catch(() => {});
            return result;
          };
          const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send, checks = new WeakSet();
          XMLHttpRequest.prototype.open = function(method, url) { checks.delete(this); if (check(url)) checks.add(this); return open.apply(this, arguments); };
          XMLHttpRequest.prototype.send = function() {
            if (checks.has(this)) this.addEventListener('load', () => { try { emit(this.responseType === 'json' ? this.response : JSON.parse(this.responseText)); } catch (_) {} }, {once: true});
            return send.apply(this, arguments);
          };
        })();
        """.Replace("__WDTT_SETTINGS__", JsonSerializer.Serialize(new { source = new Uri(url).GetLeftPart(UriPartial.Path), nonce }));
    public bool Locked { get; private set; }
    public bool Challenge { get; private set; }
    public bool Closed { get; private set; }
    public bool Failed { get; private set; }
    public bool CanFallback => !Closed && !Locked && !Challenge;
    public void Lock() => Locked = true;
    public void Fail() => Failed = true;
    public void RestartPreparation()
    {
        if (Closed || Locked) throw new InvalidOperationException();
        Failed = false;
    }
    public void Verify(bool active) { if (!Closed) Challenge = active; }
    public void Close() => Closed = true;
    public bool Accepts(string source, string expected, string context, string expectedContext, string nonce, string expectedNonce) =>
        !Closed && context == expectedContext && nonce == expectedNonce && SamePage(source, expected);
    public static bool SamePage(string value, string expected) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && Uri.TryCreate(expected, UriKind.Absolute, out var target) &&
        uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.IsDefaultPort &&
        uri.GetLeftPart(UriPartial.Path) == target.GetLeftPart(UriPartial.Path);
    public static bool Callback(string value, string expected) => value.Length <= 16384 && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && Uri.TryCreate(expected, UriKind.Absolute, out var target) &&
        uri.Scheme == target.Scheme && uri.Host == target.Host && uri.Port == target.Port && uri.UserInfo.Length == 0 && uri.AbsolutePath == target.AbsolutePath;
    public static bool IsLanding(string value, string target) =>
        BrowserInteraction.TrustedPage(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        Uri.TryCreate(target, UriKind.Absolute, out var page) && uri.AbsolutePath == page.AbsolutePath &&
        (uri.Host == page.Host || uri.Host == "m." + page.Host || uri.Host == "www." + page.Host);
    public static bool IsAuthenticationPage(string value) => BrowserInteraction.TrustedPage(value) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Host is "id.vk.ru" or "id.vk.com" or "login.vk.ru" or "login.vk.com" ||
         uri.Host.EndsWith(".id.vk.ru", StringComparison.Ordinal) || uri.Host.EndsWith(".id.vk.com", StringComparison.Ordinal) ||
         uri.Host.EndsWith(".login.vk.ru", StringComparison.Ordinal) || uri.Host.EndsWith(".login.vk.com", StringComparison.Ordinal) ||
         uri.Host is "vk.ru" or "vk.com" or "m.vk.ru" or "m.vk.com" or "www.vk.ru" or "www.vk.com" &&
         (uri.AbsolutePath == "/login" || uri.AbsolutePath.StartsWith("/login/", StringComparison.Ordinal)));
    public static bool IsMobileHome(string value) => BrowserInteraction.TrustedPage(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.Host is "m.vk.ru" or "m.vk.com" && uri.AbsolutePath.TrimEnd('/') is "" or "/feed";
    public static string MobileUserAgent(string desktop) =>
        "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) " +
        (System.Text.RegularExpressions.Regex.Match(desktop, @"Chrome/[0-9.]+") is { Success: true } match ? match.Value : "Chrome/131.0.0.0") + " Mobile Safari/537.36";
    public static bool ResourceTarget(RemoteBrowserResource resource) => RemoteDocuments.ServiceUrl(resource.Url) &&
        (resource.Protected ? RemoteDocuments.ServiceUrl(resource.Target) :
            Uri.TryCreate(resource.Target, UriKind.Absolute, out var target) && target.Scheme == "https" && target.IsDefaultPort &&
            target.UserInfo.Length == 0 && target.Query.Length == 0 && target.Fragment.Length == 0 &&
            target.Host is "api.vk.ru" or "api.vk.com");
    public static void ClaimRequest(string directory, string context, string requestId)
    {
        if (requestId.Length is < 16 or > 128 || requestId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ProfileEditException("Запрос страницы не прошёл проверку.");
        for (var parent = new DirectoryInfo(Path.GetFullPath(directory)); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new ProfileEditException("Каталог запросов недоступен.");
        Directory.CreateDirectory(directory);
        if (Directory.EnumerateFiles(directory).Take(16385).Count() > 16384)
            throw new ProfileEditException("Хранилище журнала запросов заполнено. Получение остановлено без повтора.");
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context + "|" + requestId))).ToLowerInvariant();
        try
        {
            using var output = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.WriteByte(1); output.Flush(true);
        }
        catch (IOException) { throw new ProfileEditException("Этот запрос уже начинался. Автоматический повтор отключён."); }
    }
}

// Provider-neutral authenticated envelope. The page supplies opaque data only.
public sealed class ProtectedBrowserExchange : IDisposable
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEECxFJu55s4aJHQIWzzGLegkLacvTHxdZDB2tFyAD8d33krcIJtJohsMJorGy4gKmdTqWwNCiNE2+9gkIZhetyQ==";
    private static readonly byte[] Context = Encoding.UTF8.GetBytes("wdtt-native-e2e-v1");
    private readonly byte[] key, digest;
    public byte[] Request { get; }
    public ProtectedBrowserExchange(byte[] body) : this(body, Convert.FromBase64String(PublicKey)) { }
    internal ProtectedBrowserExchange(byte[] body, byte[] publicKey)
    {
        if (body.Length > 768) throw new InvalidDataException();
        using var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var server = ECDiffieHellman.Create(); server.ImportSubjectPublicKeyInfo(publicKey, out int consumed);
        if (consumed != publicKey.Length || server.KeySize != 256) throw new InvalidDataException();
        byte[] shared = pair.DeriveRawSecretAgreement(server.PublicKey);
        key = SHA256.HashData(shared.Concat(Context).ToArray()); CryptographicOperations.ZeroMemory(shared);
        digest = SHA256.HashData(body);
        byte[] nonce = RandomNumberGenerator.GetBytes(12), cipher = new byte[body.Length], tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, body, cipher, tag, Context.Concat(Encoding.UTF8.GetBytes(":request")).ToArray());
        Request = JsonSerializer.SerializeToUtf8Bytes(new { e = Convert.ToBase64String(pair.ExportSubjectPublicKeyInfo()), n = Convert.ToBase64String(nonce), c = Convert.ToBase64String(cipher.Concat(tag).ToArray()) });
        if (Request.Length > 768) { Dispose(); throw new InvalidDataException(); }
    }
    public byte[] Response(byte[] raw)
    {
        if (raw.Length > 100000) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
        var names = doc.RootElement.EnumerateObject().Select(item => item.Name).ToArray();
        if (names.Length != 2 || names.Distinct().Count() != 2 || !names.Contains("n") || !names.Contains("c")) throw new InvalidDataException();
        byte[] nonce = Convert.FromBase64String(doc.RootElement.GetProperty("n").GetString()!), cipher = Convert.FromBase64String(doc.RootElement.GetProperty("c").GetString()!);
        if (nonce.Length != 12 || cipher.Length is < 16 or > 65536) throw new InvalidDataException();
        byte[] plain = new byte[cipher.Length - 16];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length), plain, Context.Concat(Encoding.UTF8.GetBytes(":response:")).Concat(digest).ToArray());
        return plain;
    }
    public void Dispose() { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(digest); }
    public override string ToString() => "ProtectedBrowserExchange [protected]";
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

// Authenticates release data independently of GitHub account/CDN integrity.
// These are public verification keys; private release keys never ship here.
public static class SignedUpdateManifest
{
    public const string FileName = "windows-update.json";
    public const int MaxBytes = 16384;
    public static string Url(ApplicationUpdate update)
    {
        string tag = ApplicationUpdates.ReleaseTag(update) ?? throw Invalid();
        return $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/{FileName}";
    }

    public static ApplicationUpdate Authenticate(ReadOnlySpan<byte> envelope, ApplicationUpdate candidate,
        IReadOnlyDictionary<string, string>? keys = null)
    {
        if (envelope.Length is < 1 or > MaxBytes || !ApplicationUpdateTransaction.ValidOrigin(candidate) ||
            candidate.ManifestUrl != Url(candidate)) throw Invalid();
        try
        {
            using var outer = Parse(envelope.ToArray(), ["format", "key_id", "payload", "signature"]);
            var root = outer.RootElement;
            if (root.GetProperty("format").GetInt32() != 1) throw Invalid();
            string id = root.GetProperty("key_id").GetString() ?? "";
            if (!(keys ?? UpdateSigningKeys.PublicKeys).TryGetValue(id, out string? publicKey)) throw Invalid();
            byte[] payload = Convert.FromBase64String(root.GetProperty("payload").GetString() ?? "");
            byte[] signature = Convert.FromBase64String(root.GetProperty("signature").GetString() ?? "");
            if (payload.Length is < 1 or > 8192 || signature.Length is < 64 or > 80) throw Invalid();
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out int read);
            if (read != Convert.FromBase64String(publicKey).Length || key.KeySize != 256 ||
                !key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) throw Invalid();
            using var document = Parse(payload, ["format", "product", "platform", "version", "channel", "tag", "url", "bytes", "sha256"]);
            root = document.RootElement;
            string hash = root.GetProperty("sha256").GetString() ?? "";
            if (root.GetProperty("format").GetInt32() != 1 || root.GetProperty("product").GetString() != "TARVIS" ||
                root.GetProperty("platform").GetString() != "windows-x64" ||
                root.GetProperty("version").GetString() != candidate.DisplayVersion ||
                root.GetProperty("channel").GetString() != (candidate.Label.Length == 0 ? "stable" : "beta") ||
                root.GetProperty("tag").GetString() != ApplicationUpdates.ReleaseTag(candidate) ||
                root.GetProperty("url").GetString() != candidate.Download.AbsoluteUri ||
                root.GetProperty("bytes").GetInt64() != candidate.Bytes ||
                !Regex.IsMatch(hash, "\\A[a-f0-9]{64}\\z") || candidate.Sha256.Length > 0 && candidate.Sha256 != hash) throw Invalid();
            var result = candidate with { Sha256 = hash, SignedManifest = new UTF8Encoding(false, true).GetString(envelope) };
            if (!ApplicationUpdateTransaction.CanDownload(result, new Version(0, 0, 0))) throw Invalid();
            return result;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or
            KeyNotFoundException or CryptographicException or ArgumentException or OverflowException)
        { throw Invalid(); }
    }

    private static JsonDocument Parse(byte[] bytes, string[] fields)
    {
        var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) { document.Dispose(); throw Invalid(); }
        var names = root.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Length != fields.Length || names.Distinct(StringComparer.Ordinal).Count() != fields.Length ||
            names.Except(fields, StringComparer.Ordinal).Any()) { document.Dispose(); throw Invalid(); }
        return document;
    }

    private static UpdatePackageException Invalid() => new("Не удалось подтвердить подлинность обновления TARVIS. Установка заблокирована; повторите проверку позже.");
}

public sealed class SignedManifestUpdateVerifier(IReadOnlyDictionary<string, string>? keys = null) : IUpdatePackageVerifier
{
    public Task VerifyAsync(string path, ApplicationUpdate update, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (Encoding.UTF8.GetByteCount(update.SignedManifest) > SignedUpdateManifest.MaxBytes) throw new UpdatePackageException("Описание обновления слишком большое.");
        var authenticated = SignedUpdateManifest.Authenticate(Encoding.UTF8.GetBytes(update.SignedManifest), update, keys);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != authenticated.Bytes || !CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(file), Convert.FromHexString(authenticated.Sha256)))
            throw new UpdatePackageException("Скачанный установщик изменён. Удалите его и повторите скачивание.");
        token.ThrowIfCancellationRequested();
    }, token);
}

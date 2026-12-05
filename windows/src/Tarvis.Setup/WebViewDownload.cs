using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tarvis.Setup;

internal sealed record SetupProgress(string Message, long Received = 0, long? Total = null, bool CanCancel = false)
{
    internal int? Percentage => Total is > 0 ? (int)Math.Clamp(Received * 100.0 / Total.Value, 0, 100) : null;
}

internal sealed record WebViewArtifact(Uri Url, long Bytes, string Sha256)
{
    // Тот же закреплённый пакет проверяется сборщиком для офлайн-варианта.
    // Нет поиска зеркал, изменяемого latest URL или адресов из командной строки.
    internal static WebViewArtifact Read(Stream source)
    {
        using var json = JsonDocument.Parse(source);
        var root = json.RootElement;
        if (root.GetProperty("architecture").GetString() != "x64" ||
            !Uri.TryCreate(root.GetProperty("url").GetString(), UriKind.Absolute, out var url) ||
            url.Scheme != "https" || url.Host != "msedge.sf.dl.delivery.mp.microsoft.com" || !url.IsDefaultPort ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            !url.AbsolutePath.StartsWith("/filestreamingservice/files/", StringComparison.Ordinal) ||
            !url.AbsolutePath.EndsWith("/MicrosoftEdgeWebView2RuntimeInstallerX64.exe", StringComparison.Ordinal))
            throw new InvalidDataException("Некорректный официальный источник WebView2.");
        long bytes = root.GetProperty("bytes").GetInt64();
        string hash = root.GetProperty("sha256").GetString() ?? "";
        if (bytes is < 50 * 1024 * 1024 or > 512 * 1024 * 1024 || hash.Length != 64 ||
            hash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Некорректное закрепление WebView2.");
        return new(url, bytes, hash);
    }
}

internal static class WebViewDownload
{
    internal static async Task<FileStream> FetchAsync(HttpClient client, WebViewArtifact artifact, string destination,
        Action<SetupProgress> progress, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        bool created = false, verified = false;
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress(new("Загружаем Microsoft Edge WebView2 с серверов Microsoft…", 0, artifact.Bytes, true));
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await client.GetAsync(artifact.Url, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            // HttpClient этого установщика запрещает перенаправления. Ответ, размер
            // и SHA-256 должны соответствовать именно проверенному при сборке файлу.
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is long length && length != artifact.Bytes ||
                response.Content.Headers.ContentEncoding.Count != 0)
                throw new SetupFailure(12030, "Сервер Microsoft не выдал ожидаемый пакет WebView2. Повторите загрузку позже или используйте офлайн-установщик TARVIS.");
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                byte[] buffer = new byte[128 * 1024]; long total = 0;
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(45));
                    int count;
                    try { count = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
                    catch (IOException) { throw new SetupFailure(12030, "Загрузка WebView2 прервалась. Проверьте интернет и повторите попытку либо используйте офлайн-установщик TARVIS."); }
                    if (count == 0) break;
                    total += count;
                    if (total > artifact.Bytes) throw InvalidPackage();
                    await output.WriteAsync(buffer.AsMemory(0, count), linked.Token).ConfigureAwait(false);
                    if (clock.ElapsedMilliseconds >= 100 || total == artifact.Bytes)
                    {
                        progress(new("Загружаем Microsoft Edge WebView2 с серверов Microsoft…", total, artifact.Bytes, true));
                        clock.Restart();
                    }
                }
                if (total != artifact.Bytes) throw InvalidPackage();
                await output.FlushAsync(linked.Token).ConfigureAwait(false); output.Flush(true);
            }
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            progress(new("Загрузка завершена. Проверяем целостность пакета Microsoft Edge WebView2…"));
            var locked = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(locked, linked.Token).ConfigureAwait(false),
                    Convert.FromHexString(artifact.Sha256))) throw InvalidPackage();
                linked.Token.ThrowIfCancellationRequested();
                verified = true;
                return locked; // Держать блокировку до завершения дочернего установщика.
            }
            catch { locked.Dispose(); throw; }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { throw new SetupFailure(1602, "Загрузка отменена. Установка TARVIS не началась. Её можно повторить позже."); }
        catch (OperationCanceledException)
        { throw new SetupFailure(12002, "Загрузка WebView2 заняла слишком много времени или соединение остановилось. Проверьте интернет и повторите попытку либо используйте офлайн-установщик TARVIS."); }
        catch (HttpRequestException)
        { throw new SetupFailure(12029, "Не удалось загрузить WebView2 с серверов Microsoft. Проверьте интернет и повторите попытку либо используйте офлайн-установщик TARVIS."); }
        catch (IOException)
        { throw new SetupFailure(1603, "Не удалось сохранить пакет WebView2. Проверьте свободное место и доступ к временной папке, затем повторите установку."); }
        finally
        {
            // При успехе файл остаётся до общего finally Package.
            // CreateNew не позволяет затронуть чужой уже существующий файл.
            if (created && !verified)
                try { File.Delete(destination); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static SetupFailure InvalidPackage() => new(12030,
        "Проверка загруженного WebView2 не пройдена: размер или SHA-256 не совпал. Файл не запущен. Повторите загрузку либо используйте офлайн-установщик TARVIS.");
}

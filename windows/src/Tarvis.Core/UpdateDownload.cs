using System.Net;

namespace Tarvis.Core;

internal static class UpdateDownload
{
    public static async Task<HttpResponseMessage> ResponseAsync(HttpClient http, Uri uri, CancellationToken token)
    {
        for (int redirect = 0; redirect <= 3; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Tarvis-Windows-Updater/1");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri != uri)
            { response.Dispose(); throw new UpdatePackageException("Непредусмотренное перенаправление загрузки."); }
            if (response.StatusCode == HttpStatusCode.OK) return response;
            var location = response.Headers.Location;
            bool redirected = response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
            response.Dispose();
            if (!redirected || redirect == 3 || location == null || !location.IsAbsoluteUri || location.Scheme != "https" ||
                location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com") ||
                !location.IsDefaultPort || location.UserInfo.Length > 0 || location.Fragment.Length > 0)
                throw new UpdatePackageException("Не удалось скачать файл из официального выпуска.");
            uri = location;
        }
        throw new UpdatePackageException("Не удалось скачать обновление.");
    }

    public static async Task<byte[]> ReadSmallAsync(HttpClient http, Uri uri, int maximum, CancellationToken token)
    {
        using var response = await ResponseAsync(http, uri, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > maximum || response.Content.Headers.ContentRange != null ||
            response.Content.Headers.ContentEncoding.Count > 0) throw new UpdatePackageException("Некорректное описание обновления.");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream(); byte[] buffer = new byte[4096]; int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > maximum) throw new UpdatePackageException("Описание обновления слишком большое.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}

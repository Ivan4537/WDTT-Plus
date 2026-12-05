using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

public sealed record ApplicationUpdate(Version Version, Uri Release, Uri Download, long Bytes, string Label = "", bool IsSetup = false, string Sha256 = "",
    string ManifestUrl = "", string SignedManifest = "")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayVersion => Version.ToString(3) + (Label.Length > 0 ? "-" + Label : "");
}

// Discovery and authenticated metadata do not download or run an installer.
public sealed class ApplicationUpdates(HttpClient http, IReadOnlyDictionary<string, string>? verificationKeys = null)
{
    public const string Releases = "https://github.com/Ivan4537/WDTT-Plus/releases";
    public const string Endpoint = "https://api.github.com/repos/Ivan4537/WDTT-Plus/releases?per_page=100";
    public async Task<ApplicationUpdate?> CheckAsync(Version installed, CancellationToken token = default, bool includePrereleases = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd($"Tarvis-Windows/{installed}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != Endpoint)
            throw new InvalidDataException("Не удалось проверить выпуски Windows.");
        if (response.Content.Headers.ContentLength > 2 * 1024 * 1024) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var output = new MemoryStream(); byte[] buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, deadline.Token)) != 0)
        {
            if (output.Length + count > 2 * 1024 * 1024) throw new InvalidDataException();
            output.Write(buffer, 0, count);
        }
        var update = Select(output.ToArray(), installed, includePrereleases);
        if (update == null || update.ManifestUrl.Length == 0) return update;
        byte[] envelope = await UpdateDownload.ReadSmallAsync(http, new Uri(update.ManifestUrl), SignedUpdateManifest.MaxBytes, deadline.Token);
        return SignedUpdateManifest.Authenticate(envelope, update, verificationKeys);
    }
    public static ApplicationUpdate? Select(byte[] json, Version installed, bool includePrereleases = false)
    {
        if (json.Length > 2 * 1024 * 1024) throw new InvalidDataException();
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 100) throw new InvalidDataException();
        ApplicationUpdate? selected = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            var tagMatch = Regex.Match(tag, @"\A(?:windows-)?v([1-9][0-9]{0,2})(?:\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4}))?(?:-(beta\.[1-9][0-9]{0,3}))?\z");
            if (!tagMatch.Success || tag.StartsWith("windows-", StringComparison.Ordinal) && !tagMatch.Groups[2].Success) continue;
            string number = tagMatch.Groups[1].Value + "." + (tagMatch.Groups[2].Success ? tagMatch.Groups[2].Value : "0") + "." + (tagMatch.Groups[3].Success ? tagMatch.Groups[3].Value : "0");
            string label = tagMatch.Groups[4].Value;
            bool preview = release.GetProperty("prerelease").GetBoolean();
            if (preview != (label.Length > 0) || preview && !includePrereleases ||
                !Version.TryParse(number, out var version) || version.Major > 255 || version.Minor > 255 || version.Build > 65535 || version <= installed) continue;
            string page = Releases + "/tag/" + tag;
            if (release.GetProperty("html_url").GetString() != page) continue;
            var assets = release.GetProperty("assets");
            if (assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > 256) throw new InvalidDataException();
            var names = assets.EnumerateArray().Select(x => x.GetProperty("name").GetString() ?? "").ToArray();
            string prefix = $"TARVIS-{number}-x64" + (label.Length > 0 ? "-" + label : "");
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                bool setup = name == prefix + "-setup.exe";
                if (!setup && name != prefix + ".msi" || names.Count(x => x == name) != 1) continue;
                string download = $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/{name}";
                long bytes = asset.GetProperty("size").GetInt64();
                if (asset.GetProperty("browser_download_url").GetString() != download ||
                    asset.GetProperty("state").GetString() != "uploaded" || bytes is < 1 or > 1024L * 1024 * 1024) continue;
                // At the same version prefer stable, then the latest beta, then
                // the standalone EXE. MSI remains a supported older fallback.
                int beta = label.Length == 0 ? int.MaxValue : int.Parse(label[5..], System.Globalization.CultureInfo.InvariantCulture);
                int previousBeta = selected != null && selected.Label.Length > 0 ? int.Parse(selected.Label[5..], System.Globalization.CultureInfo.InvariantCulture) : int.MaxValue;
                if (selected == null || version > selected.Version || version == selected.Version &&
                    (beta > previousBeta || beta == previousBeta && setup && !selected.IsSetup))
                {
                    string digest = asset.TryGetProperty("digest", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                    string sha256 = Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z") ? digest[7..] : "";
                    string manifest = "";
                    if (setup && names.Count(x => x == SignedUpdateManifest.FileName) == 1)
                    {
                        var entry = assets.EnumerateArray().Single(x => x.GetProperty("name").GetString() == SignedUpdateManifest.FileName);
                        string expected = $"https://github.com/Ivan4537/WDTT-Plus/releases/download/{tag}/{SignedUpdateManifest.FileName}";
                        if (entry.GetProperty("browser_download_url").GetString() == expected && entry.GetProperty("state").GetString() == "uploaded" &&
                            entry.GetProperty("size").GetInt64() is > 0 and <= SignedUpdateManifest.MaxBytes) manifest = expected;
                    }
                    selected = new(version, new(page), new(download), bytes, label, setup, sha256, manifest);
                }
            }
        }
        return selected;
    }

    public static string? ReleaseTag(ApplicationUpdate update)
    {
        if (!update.Release.IsAbsoluteUri) return null;
        string number = update.Version.ToString(3), suffix = update.Label.Length == 0 ? "" : "-" + update.Label;
        foreach (string tag in new[] { "windows-v" + number + suffix, "v" + number + suffix,
            update.Version.Minor == 0 && update.Version.Build == 0 && suffix.Length == 0 ? "v" + update.Version.Major : "" })
            if (tag.Length > 0 && update.Release.AbsoluteUri == Releases + "/tag/" + tag) return tag;
        return null;
    }
}

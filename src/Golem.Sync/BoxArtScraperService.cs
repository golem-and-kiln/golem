using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Golem.Sync;

/// <summary>
/// Clean-room, keyless-by-default box-art scraper shared by Golem Build and Golem Play.
/// Default tier uses Libretro Thumbnails (exact No-Intro/Redump box art) + explicit Wikipedia slugs,
/// with an optional exact-ID SteamGridDB upgrade for uniform 2:3 vertical posters when an API key is set.
/// </summary>
public static class BoxArtScraperService
{
    private const string SgdbBaseUrl = "https://www.steamgriddb.com/api/v2";

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly Regex MetadataSuffixRegex = new(
        @"\s*[\(\[](?:USA|U|E|J|JP|Europe|Japan|World|En(?:,[A-Za-z]{2})*|J,\s*En-Translation|English(?:\s+v[\d\.]+)?|Rev\s*\d+|v[\d\.]+|!|b\d+|h\d+|t\d+|Disc\s*\d+|Proto|Beta)[\)\]]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Golem/1.0 (+https://github.com/sheeshfr-mods/golem)");
        return client;
    }

    public static string? ResolveLibretroSystemRepo(string? platform, string? explicitSystem = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitSystem))
        {
            return explicitSystem.Trim();
        }

        return (platform ?? "").Trim().ToLowerInvariant() switch
        {
            "n64" => "Nintendo_-_Nintendo_64",
            "ps1" or "psx" => "Sony_-_PlayStation",
            "ps2" => "Sony_-_PlayStation_2",
            _ => null
        };
    }

    public static string BuildLibretroBoxartUrl(string systemRepo, string libretroName)
    {
        string cleanSys = Uri.EscapeDataString(systemRepo.Trim());
        string fileName = libretroName.Trim().EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? libretroName.Trim()
            : $"{libretroName.Trim()}.png";
        return $"https://raw.githubusercontent.com/libretro-thumbnails/{cleanSys}/master/Named_Boxarts/{Uri.EscapeDataString(fileName)}";
    }

    public static List<string> BuildLibretroNameCandidates(
        string displayTitle,
        string? rawTitle = null,
        string? explicitLibretroName = null)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            string clean = s.Trim();
            if (clean.Length > 0 && seen.Add(clean))
            {
                candidates.Add(clean);
            }
        }

        // 1. Exact deterministic name from golem_catalog.json comes first.
        Add(explicitLibretroName);

        // 2. Normalized Libretro naming (No-Intro replaces ':' with ' - ' or '_').
        string cleanTitle = StripRomTags(displayTitle);
        string libTitle = cleanTitle.Replace(": ", " - ", StringComparison.Ordinal).Replace(":", " - ", StringComparison.Ordinal);
        string underTitle = cleanTitle.Replace(": ", "_ ", StringComparison.Ordinal).Replace(":", "_", StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(rawTitle))
        {
            string cleanRaw = StripRomTags(rawTitle);
            if (!string.IsNullOrWhiteSpace(cleanRaw))
            {
                Add($"{cleanRaw} (USA)");
                Add($"{cleanRaw} (Europe)");
            }
        }

        if (!string.IsNullOrWhiteSpace(libTitle))
        {
            Add($"{libTitle} (USA)");
            Add($"{libTitle} (Europe)");
            Add($"{libTitle} (USA) (En,Fr,Es)");
            Add($"{libTitle} (Europe) (En,Fr,Es,It)");
            Add($"{libTitle} (USA, Europe)");
        }
        if (!string.IsNullOrWhiteSpace(underTitle) && !string.Equals(underTitle, libTitle, StringComparison.OrdinalIgnoreCase))
        {
            Add($"{underTitle} (USA)");
            Add($"{underTitle} (Europe)");
        }

        return candidates;
    }

    public static async Task<(byte[] Bytes, string Extension, string SourceLabel)?> TryFetchCoverAsync(
        string platform,
        string displayTitle,
        string? rawTitle = null,
        string? libretroSystem = null,
        string? libretroName = null,
        string? wikipediaSlug = null,
        int? steamGridDbGameId = null,
        string? steamGridDbApiKey = null,
        CancellationToken ct = default)
    {
        // Tier 0 (Optional Upgrade): deterministic exact-ID SteamGridDB 2:3 vertical grid when API key is configured.
        if (!string.IsNullOrWhiteSpace(steamGridDbApiKey) && steamGridDbGameId is int sgdbId && sgdbId > 0)
        {
            var sgdbCover = await TryFetchSteamGridDbGridByIdAsync(steamGridDbApiKey.Trim(), sgdbId, ct).ConfigureAwait(false);
            if (sgdbCover is not null)
            {
                return (sgdbCover.Value.Bytes, sgdbCover.Value.Extension, "SteamGridDB");
            }
        }

        // Tier 1 (Keyless Default for Consoles): Libretro Thumbnails Named_Boxarts.
        string? sysRepo = ResolveLibretroSystemRepo(platform, libretroSystem);
        if (!string.IsNullOrWhiteSpace(sysRepo))
        {
            foreach (string cand in BuildLibretroNameCandidates(displayTitle, rawTitle, libretroName))
            {
                ct.ThrowIfCancellationRequested();
                string url = BuildLibretroBoxartUrl(sysRepo, cand);
                var img = await TryDownloadImageAsync(url, ct).ConfigureAwait(false);
                if (img is not null)
                {
                    return (img.Value.Bytes, img.Value.Extension, "Libretro Thumbnails");
                }
            }
        }

        // Tier 2 (Keyless Default when explicit WikipediaSlug is set): Wikipedia REST summary image.
        if (!string.IsNullOrWhiteSpace(wikipediaSlug))
        {
            var wikiImg = await TryFetchWikipediaCoverAsync(wikipediaSlug.Trim(), ct).ConfigureAwait(false);
            if (wikiImg is not null)
            {
                return (wikiImg.Value.Bytes, wikiImg.Value.Extension, "Wikipedia");
            }
        }

        return null;
    }

    private static async Task<(byte[] Bytes, string Extension)?> TryFetchSteamGridDbGridByIdAsync(
        string apiKey,
        int gameId,
        CancellationToken ct)
    {
        foreach (string querySuffix in new[] { "?dimensions=600x900", "" })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{SgdbBaseUrl}/grids/game/{gameId}{querySuffix}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement dataEl) || dataEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement item in dataEl.EnumerateArray())
                {
                    string? url = item.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    var img = await TryDownloadImageAsync(url, ct).ConfigureAwait(false);
                    if (img is not null) return img;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }
        return null;
    }

    private static async Task<(byte[] Bytes, string Extension)?> TryFetchWikipediaCoverAsync(
        string slug,
        CancellationToken ct)
    {
        try
        {
            string url = $"https://en.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(slug)}";
            using HttpResponseMessage resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            string? imgUrl = null;
            if (root.TryGetProperty("originalimage", out var origEl) && origEl.TryGetProperty("source", out var osEl))
            {
                imgUrl = osEl.GetString();
            }
            if (string.IsNullOrWhiteSpace(imgUrl)
                && root.TryGetProperty("thumbnail", out var thEl)
                && thEl.TryGetProperty("source", out var tsEl))
            {
                imgUrl = tsEl.GetString();
            }
            if (string.IsNullOrWhiteSpace(imgUrl)) return null;

            return await TryDownloadImageAsync(imgUrl, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(byte[] Bytes, string Extension)?> TryDownloadImageAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 1024) return null;

            string ext = mediaType?.ToLowerInvariant() switch
            {
                "image/jpeg" or "image/jpg" => ".jpg",
                "image/webp" => ".webp",
                _ => ".png"
            };
            if (ext == ".png" && (url.Contains(".jpg", StringComparison.OrdinalIgnoreCase) || url.Contains(".jpeg", StringComparison.OrdinalIgnoreCase)))
            {
                ext = ".jpg";
            }
            return (bytes, ext);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string StripRomTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = MetadataSuffixRegex.Replace(raw.Trim(), "");
        return MultiSpaceRegex.Replace(s, " ").Trim(' ', '-', ':');
    }
}

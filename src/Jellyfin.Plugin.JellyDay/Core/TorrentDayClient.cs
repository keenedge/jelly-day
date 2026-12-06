using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>
/// TorrentDay client. Uses the site's t.json search endpoint with a browser cookie (the same approach Jackett uses).
/// </summary>
public class TorrentDayClient
{
    /// <summary>TorrentDay category ids -> (label, kind). Kind drives the download folder.</summary>
    public static readonly IReadOnlyDictionary<string, (string Label, string Kind)> Categories = new Dictionary<string, (string, string)>
    {
        ["25"] = ("Movies/480p", "movie"), ["96"] = ("Movies/4K", "movie"), ["11"] = ("Movies/Bluray", "movie"),
        ["5"] = ("Movies/Bluray-Full", "movie"), ["103"] = ("Movies/Cam", "movie"), ["3"] = ("Movies/DVD-R", "movie"),
        ["21"] = ("Movies/MP4", "movie"), ["22"] = ("Movies/Non-English", "movie"), ["13"] = ("Movies/Packs", "movie"),
        ["44"] = ("Movies/SD/x264", "movie"), ["48"] = ("Movies/x265", "movie"), ["1"] = ("Movies/XviD", "movie"),
        ["24"] = ("TV/480p", "tv"), ["104"] = ("TV/4K", "tv"), ["32"] = ("TV/Bluray", "tv"), ["31"] = ("TV/DVD-R", "tv"),
        ["33"] = ("TV/DVD-Rip", "tv"), ["46"] = ("TV/Mobile", "tv"), ["82"] = ("TV/Non-English", "tv"),
        ["14"] = ("TV/Packs", "tv"), ["26"] = ("TV/SD/x264", "tv"), ["7"] = ("TV/x264", "tv"), ["34"] = ("TV/x265", "tv"),
        ["2"] = ("TV/XviD", "tv"), ["29"] = ("Anime", "tv"), ["30"] = ("Documentary", "other"),
        ["17"] = ("Music/Audio", "other"), ["27"] = ("Music/Flac", "other"), ["20"] = ("Books", "other"),
        ["42"] = ("Audio Books", "other"),
    };

    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _cookie;
    private readonly string _userAgent;

    /// <summary>Initializes a new instance of the <see cref="TorrentDayClient"/> class.</summary>
    /// <param name="http">An HttpClient whose handler does not follow redirects or manage cookies.</param>
    /// <param name="baseUrl">TorrentDay mirror.</param>
    /// <param name="cookie">Whole Cookie header from a logged-in browser.</param>
    /// <param name="userAgent">Browser User-Agent.</param>
    public TorrentDayClient(HttpClient http, string baseUrl, string cookie, string userAgent)
    {
        if (string.IsNullOrWhiteSpace(cookie))
        {
            throw new TorrentDayException("The TorrentDay cookie is not set. An admin needs to paste it on the Jelly Day settings page.");
        }

        _http = http;
        _base = (string.IsNullOrWhiteSpace(baseUrl) ? "https://www.torrentday.com/" : baseUrl.Trim()).TrimEnd('/') + "/";
        _cookie = cookie.Trim();
        _userAgent = userAgent;
    }

    /// <summary>Builds the t.json search URL.</summary>
    /// <param name="query">Search text.</param>
    /// <param name="categories">Category ids, or empty for all.</param>
    /// <param name="freeleechOnly">Only freeleech.</param>
    /// <returns>The URL.</returns>
    public string SearchUrl(string query, IEnumerable<string>? categories, bool freeleechOnly)
    {
        var parts = new List<string>(categories ?? []);
        parts.Add("q=" + Uri.EscapeDataString(query).Replace("%20", "+", StringComparison.Ordinal));
        if (freeleechOnly)
        {
            parts.Add("free=on");
        }

        return _base + "t.json?" + string.Join(';', parts);
    }

    /// <summary>Searches TorrentDay.</summary>
    /// <param name="query">Search text.</param>
    /// <param name="categories">Category ids, or empty for all.</param>
    /// <param name="freeleechOnly">Only freeleech.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Unranked results.</returns>
    public async Task<List<Torrent>> SearchAsync(string query, IEnumerable<string>? categories, bool freeleechOnly, CancellationToken ct)
    {
        using var resp = await SendAsync(SearchUrl(query, categories, freeleechOnly), TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (resp.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect)
        {
            var loc = resp.Headers.Location?.ToString() ?? string.Empty;
            if (loc.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                throw new TorrentDayException("TorrentDay sent us to the login page: the cookie expired or is wrong. An admin needs to paste a fresh one.");
            }

            throw new TorrentDayException($"TorrentDay redirected to {loc}; try another mirror in the Jelly Day settings.");
        }

        if (resp.StatusCode != HttpStatusCode.OK)
        {
            throw new TorrentDayException($"TorrentDay search failed: HTTP {(int)resp.StatusCode}.");
        }

        var body = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return ParseResults(body);
    }

    /// <summary>Reads t.json. Tolerates what strict JSON rejects but TorrentDay sometimes sends in release
    /// names: invalid UTF-8 and raw control characters.</summary>
    /// <param name="body">Response body.</param>
    /// <returns>Unranked results.</returns>
    internal static List<Torrent> ParseResults(byte[] body)
    {
        body = Gunzip(body);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException first)
        {
            var text = Encoding.UTF8.GetString(body).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (!text.StartsWith('['))
            {
                var start = text.Length > 80 ? text[..80] : text;
                throw new TorrentDayException(
                    "TorrentDay returned something that is not JSON (Cloudflare or login page?). It began: " + start.ReplaceLineEndings(" "),
                    first);
            }

            // Invalid UTF-8 became U+FFFD above. Repair what TorrentDay's encoder gets wrong.
            var cleaned = Repair(text);

            try
            {
                doc = JsonDocument.Parse(cleaned);
            }
            catch (JsonException ex)
            {
                throw new TorrentDayException($"TorrentDay's results could not be read ({ex.Message}).", ex);
            }
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new TorrentDayException("TorrentDay returned an unexpected response.");
            }

            return doc.RootElement.EnumerateArray().Select(Parse).ToList();
        }
    }

    /// <summary>
    /// Makes TorrentDay's almost-JSON valid: control characters become spaces (they are only legal as whitespace
    /// between tokens), and inside strings a backslash before a character JSON can't escape (PHP-style \' for
    /// an apostrophe) is dropped, keeping the character.
    /// </summary>
    /// <param name="text">The response text.</param>
    /// <returns>Valid JSON, as far as these problems go.</returns>
    internal static string Repair(string text)
    {
        var sb = new StringBuilder(text.Length);
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch < ' ')
            {
                sb.Append(' ');
                continue;
            }

            if (!inString)
            {
                inString = ch == '"';
                sb.Append(ch);
                continue;
            }

            if (ch == '"')
            {
                inString = false;
                sb.Append(ch);
                continue;
            }

            if (ch != '\\')
            {
                sb.Append(ch);
                continue;
            }

            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (next is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't' or 'u')
            {
                sb.Append(ch).Append(next); // a valid escape: copy both, so an escaped quote doesn't end the string
                i++;
            }
            else if (next >= ' ')
            {
                // Invalid escape such as \': drop the backslash; the character itself is copied next time round.
            }
            else
            {
                sb.Append("\\\\"); // lone backslash before a control character or the end: keep it as a literal
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// TorrentDay sometimes gzips larger responses without a Content-Encoding header, so HttpClient leaves them
    /// compressed. Unpack anything that starts with the gzip signature (1f 8b).
    /// </summary>
    /// <param name="body">Response body.</param>
    /// <returns>The body, uncompressed.</returns>
    internal static byte[] Gunzip(byte[] body)
    {
        for (var i = 0; i < 3 && body.Length > 2 && body[0] == 0x1f && body[1] == 0x8b; i++)
        {
            try
            {
                using var input = new MemoryStream(body);
                using var gz = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gz.CopyTo(output);
                body = output.ToArray();
            }
            catch (InvalidDataException)
            {
                break;
            }
        }

        return body;
    }

    /// <summary>Downloads a .torrent file.</summary>
    /// <param name="torrentId">Torrent id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The .torrent bytes.</returns>
    public async Task<byte[]> DownloadAsync(int torrentId, CancellationToken ct)
    {
        var url = string.Create(CultureInfo.InvariantCulture, $"{_base}download.php/{torrentId}/{torrentId}.torrent");
        using var resp = await SendAsync(url, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        var data = resp.StatusCode == HttpStatusCode.OK ? await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : [];
        if (data.Length == 0 || data[0] != (byte)'d')
        {
            throw new TorrentDayException($"Could not download torrent {torrentId} (HTTP {(int)resp.StatusCode}).");
        }

        return data;
    }

    private async Task<HttpResponseMessage> SendAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Cookie", _cookie);
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new TorrentDayException("Could not reach TorrentDay: " + ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TorrentDayException("TorrentDay took too long to answer.", ex);
        }
    }

    private static Torrent Parse(JsonElement row)
    {
        var id = Int(row, "t");
        var cat = Str(row, "c") ?? string.Empty;
        var (label, kind) = Categories.TryGetValue(cat, out var c) ? c : ($"Cat {cat}", "other");
        var multiplier = Dbl(row, "download-multiplier");
        return new Torrent(
            id,
            Str(row, "name") ?? $"Torrent {id}",
            cat,
            label,
            kind,
            Lng(row, "size"),
            Int(row, "seeders"),
            Int(row, "leechers"),
            Int(row, "completed"),
            Int(row, "files"),
            DateTimeOffset.FromUnixTimeSeconds(Lng(row, "ctime")),
            multiplier is 0,
            string.IsNullOrEmpty(Str(row, "imdb-id")) ? null : Str(row, "imdb-id"),
            Int(row, "tmdb-id") is > 0 and var tmdb ? tmdb : null);
    }

    private static string? Str(JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static double? Dbl(JsonElement row, string key)
    {
        var s = Str(row, key);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static long Lng(JsonElement row, string key) => (long)(Dbl(row, key) ?? 0);

    private static int Int(JsonElement row, string key) => (int)Lng(row, key);
}

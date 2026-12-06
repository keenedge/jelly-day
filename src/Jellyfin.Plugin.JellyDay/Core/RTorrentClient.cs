using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>Pushes .torrent files to rtorrent over XML-RPC (Whatbox exposes https://SERVER.whatbox.ca/xmlrpc).</summary>
public class RTorrentClient
{
    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly AuthenticationHeaderValue? _auth;

    /// <summary>Initializes a new instance of the <see cref="RTorrentClient"/> class.</summary>
    /// <param name="http">HttpClient.</param>
    /// <param name="url">XML-RPC URL.</param>
    /// <param name="username">Username, or empty for no auth.</param>
    /// <param name="password">Password.</param>
    public RTorrentClient(HttpClient http, string url, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u))
        {
            throw new RTorrentException("The rtorrent XML-RPC URL is not set (for Whatbox: https://SERVER.whatbox.ca/xmlrpc).");
        }

        _http = http;
        _url = u;
        if (!string.IsNullOrEmpty(username))
        {
            _auth = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));
        }
    }

    /// <summary>Asks rtorrent for its version.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The version string.</returns>
    public async Task<string> PingAsync(CancellationToken ct)
    {
        var result = await CallAsync("system.client_version", [], ct).ConfigureAwait(false);
        return result?.Value ?? string.Empty;
    }

    /// <summary>Adds (and by default starts) a torrent.</summary>
    /// <param name="torrent">.torrent bytes.</param>
    /// <param name="directory">Download folder, or empty for rtorrent's default.</param>
    /// <param name="label">ruTorrent label.</param>
    /// <param name="start">Whether to start it right away.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task.</returns>
    public Task AddAsync(byte[] torrent, string directory, string label, bool start, CancellationToken ct)
        => AddAsync(torrent, directory, label, start, string.Empty, ct);

    /// <summary>Adds (and by default starts) a torrent, remembering which Jellyfin user asked for it.</summary>
    /// <param name="torrent">.torrent bytes.</param>
    /// <param name="directory">Download folder, or empty for rtorrent's default.</param>
    /// <param name="label">ruTorrent label.</param>
    /// <param name="start">Whether to start it right away.</param>
    /// <param name="requestedBy">Jellyfin username, shown in the downloads list.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task AddAsync(byte[] torrent, string directory, string label, bool start, string requestedBy, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(directory))
        {
            // rtorrent only creates the last folder level itself, so a new Shows/<Series>/ folder would leave
            // a multi-file torrent stopped with "Could not create directory". Best effort: execute may be blocked.
            try
            {
                await CallAsync("execute.throw", [Str(string.Empty), Str("mkdir"), Str("-p"), Str(directory)], ct).ConfigureAwait(false);
            }
            catch (RTorrentException)
            {
            }
        }

        var args = new System.Collections.Generic.List<XElement>
        {
            Str(string.Empty),
            new("base64", Convert.ToBase64String(torrent)),
        };
        if (!string.IsNullOrEmpty(directory))
        {
            args.Add(Str($"d.directory.set=\"{Quote(directory)}\""));
        }

        if (!string.IsNullOrEmpty(label))
        {
            args.Add(Str($"d.custom1.set=\"{Quote(label)}\"")); // ruTorrent shows custom1 as the label
        }

        if (!string.IsNullOrEmpty(requestedBy))
        {
            args.Add(Str($"d.custom.set=jd_user,\"{Quote(requestedBy)}\""));
        }

        // Load without starting, then start explicitly: Whatbox's rtorrent leaves load.raw_start torrents paused.
        await CallAsync("load.raw", args.ToArray(), ct, "rtorrent rejected the torrent").ConfigureAwait(false);
        if (start)
        {
            await StartAsync(InfoHash(torrent), ct).ConfigureAwait(false);
        }
    }

    /// <summary>SHA-1 of the bencoded info dict, upper-case hex, the way rtorrent names torrents.</summary>
    /// <param name="torrent">.torrent bytes.</param>
    /// <returns>The info hash.</returns>
    public static string InfoHash(byte[] torrent)
    {
        if (torrent.Length == 0 || torrent[0] != (byte)'d')
        {
            throw new RTorrentException("Not a torrent file.");
        }

        try
        {
            var i = 1;
            while (torrent[i] != (byte)'e')
            {
                var keyEnd = Skip(torrent, i);
                var colon = Array.IndexOf(torrent, (byte)':', i);
                var key = Encoding.ASCII.GetString(torrent, colon + 1, keyEnd - colon - 1);
                var valEnd = Skip(torrent, keyEnd);
                if (key == "info")
                {
                    return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(torrent.AsSpan(keyEnd, valEnd - keyEnd)));
                }

                i = valEnd;
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or FormatException)
        {
            throw new RTorrentException("The torrent file is damaged.", ex);
        }

        throw new RTorrentException("The torrent file has no info section.");
    }

    private static int Skip(byte[] data, int i)
    {
        var c = data[i];
        if (c == (byte)'i')
        {
            return Array.IndexOf(data, (byte)'e', i) + 1;
        }

        if (c == (byte)'l' || c == (byte)'d')
        {
            i++;
            while (data[i] != (byte)'e')
            {
                i = Skip(data, i);
            }

            return i + 1;
        }

        var colon = Array.IndexOf(data, (byte)':', i);
        var len = int.Parse(Encoding.ASCII.GetString(data, i, colon - i), System.Globalization.CultureInfo.InvariantCulture);
        return colon + 1 + len;
    }

    private static XElement Str(string value) => new("string", value);

    private async Task StartAsync(string hash, CancellationToken ct)
    {
        RTorrentException? last = null;
        for (var attempt = 0; attempt < 20; attempt++) // loading is asynchronous; wait up to ~5 s for it to appear
        {
            try
            {
                await CallAsync("d.open", [Str(hash)], ct).ConfigureAwait(false);
                await CallAsync("d.start", [Str(hash)], ct).ConfigureAwait(false);
                try
                {
                    await CallAsync("d.resume", [Str(hash)], ct).ConfigureAwait(false); // clears ruTorrent's "paused" state
                }
                catch (RTorrentException)
                {
                }

                return;
            }
            catch (RTorrentException ex)
            {
                last = ex;
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }

        throw new RTorrentException("The torrent was added but rtorrent would not start it: " + last?.Message, last);
    }

    /// <summary>Lists the torrents in rtorrent that carry a label.</summary>
    /// <param name="label">ruTorrent label to keep.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Matching torrents.</returns>
    public async Task<List<Download>> ListAsync(string label, CancellationToken ct)
    {
        string[] fields =
        [
            "d.hash=", "d.name=", "d.custom1=", "d.custom=jd_user", "d.size_bytes=", "d.completed_bytes=", "d.down.rate=",
            "d.up.rate=", "d.state=", "d.is_active=", "d.complete=", "d.hashing=", "d.message=", "d.directory=", "d.timestamp.started=",
        ];
        XElement? result;
        try
        {
            result = await CallAsync("d.multicall2", [Str(string.Empty), Str("main"), .. fields.Select(Str)], ct).ConfigureAwait(false);
        }
        catch (RTorrentException) when (!ct.IsCancellationRequested)
        {
            // Older or trimmed rtorrent builds may not know d.timestamp.started; try once without it.
            fields = fields[..^1];
            result = await CallAsync("d.multicall2", [Str(string.Empty), Str("main"), .. fields.Select(Str)], ct).ConfigureAwait(false);
        }

        var rows = new List<Download>();
        foreach (var row in Values(result))
        {
            var v = Values(row).Select(x => x?.Value ?? string.Empty).ToList();
            if (v.Count < 14 || !string.Equals(Uri.UnescapeDataString(v[2]), label, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            rows.Add(new Download(
                v[0],
                v[1],
                Uri.UnescapeDataString(v[3]),
                Long(v[4]),
                Long(v[5]),
                Long(v[6]),
                Long(v[7]),
                v[8] == "1",
                v[9] == "1",
                v[10] == "1",
                v[11] != "0" && v[11].Length > 0,
                v[12],
                v[13],
                v.Count > 14 ? Long(v[14]) : 0));
        }

        return rows;
    }

    /// <summary>Moves every torrent with one label to another (ruTorrent's label is d.custom1).</summary>
    /// <param name="from">Current label.</param>
    /// <param name="to">New label.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>How many torrents were moved.</returns>
    public async Task<int> RelabelAsync(string from, string to, CancellationToken ct)
    {
        var result = await CallAsync("d.multicall2", [Str(string.Empty), Str("main"), Str("d.hash="), Str("d.custom1=")], ct).ConfigureAwait(false);
        var moved = 0;
        foreach (var row in Values(result))
        {
            var v = Values(row).Select(x => x?.Value ?? string.Empty).ToList();
            if (v.Count < 2 || !string.Equals(Uri.UnescapeDataString(v[1]), from, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            await CallAsync("d.custom1.set", [Str(v[0]), Str(to)], ct).ConfigureAwait(false);
            moved++;
        }

        return moved;
    }

    private static long Long(string s) => long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    // The typed child of an XML-RPC <value>: <array> -> each <data>/<value>, or the scalar itself.
    private static IEnumerable<XElement?> Values(XElement? value)
    {
        var array = value?.Element("array")?.Element("data");
        if (array is null)
        {
            yield break;
        }

        foreach (var v in array.Elements("value"))
        {
            yield return v.Elements().FirstOrDefault() is { } typed && typed.Name != "array" ? typed : v;
        }
    }

    /// <summary>Builds an XML-RPC request body.</summary>
    /// <param name="method">Method name.</param>
    /// <param name="args">Typed values, e.g. &lt;string&gt;.</param>
    /// <returns>The XML.</returns>
    internal static string BuildCall(string method, XElement[] args)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(
                "methodCall",
                new XElement("methodName", method),
                new XElement("params", args.Select(a => new XElement("param", new XElement("value", a))))));
        return doc.Declaration + doc.ToString(SaveOptions.DisableFormatting);
    }

    private static string Quote(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private async Task<XElement?> CallAsync(string method, XElement[] args, CancellationToken ct, string failure = "Could not reach rtorrent")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = new StringContent(BuildCall(method, args), Encoding.UTF8, "text/xml"),
        };
        req.Headers.Authorization = _auth;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        string body;
        try
        {
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var hint = (int)resp.StatusCode == 401 ? " (check the Whatbox username and password)" : string.Empty;
                throw new RTorrentException($"{failure}: HTTP {(int)resp.StatusCode}{hint}.");
            }

            body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new RTorrentException($"{failure}: {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new RTorrentException($"{failure}: timed out.", ex);
        }

        XDocument doc;
        try
        {
            doc = XDocument.Parse(body);
        }
        catch (XmlException ex)
        {
            throw new RTorrentException($"{failure}: the reply was not XML-RPC.", ex);
        }

        var fault = doc.Root?.Element("fault");
        if (fault is not null)
        {
            var msg = fault.Descendants("member")
                .FirstOrDefault(m => (string?)m.Element("name") == "faultString")?
                .Element("value")?.Value ?? "unknown fault";
            throw new RTorrentException($"{failure}: {msg}");
        }

        return doc.Root?.Element("params")?.Element("param")?.Element("value");
    }
}

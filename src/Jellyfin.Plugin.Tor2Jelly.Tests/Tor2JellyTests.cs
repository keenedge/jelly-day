using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.Tor2Jelly.Configuration;
using Jellyfin.Plugin.Tor2Jelly.Core;
using Jellyfin.Plugin.Tor2Jelly.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Jellyfin.Plugin.Tor2Jelly.Tests;

public class Tor2JellyTests
{
    private static readonly object[] Rows =
    [
        new Dictionary<string, object> { ["t"] = 1, ["name"] = "Some.Movie.2024.2160p.UHD.BluRay.REMUX.HDR.HEVC-GRP", ["c"] = 96, ["size"] = 60_000_000_000, ["seeders"] = 40, ["leechers"] = 2, ["completed"] = 300, ["files"] = 1, ["ctime"] = 1733400000, ["download-multiplier"] = 1 },
        new Dictionary<string, object> { ["t"] = 2, ["name"] = "Some.Movie.2024.1080p.WEB-DL.x264-GRP", ["c"] = 11, ["size"] = 8_000_000_000, ["seeders"] = 120, ["leechers"] = 5, ["completed"] = 900, ["files"] = 1, ["ctime"] = 1733400000, ["download-multiplier"] = 0 },
        new Dictionary<string, object> { ["t"] = 3, ["name"] = "Some.Movie.2024.HDCAM.x264-BAD", ["c"] = 103, ["size"] = 1_500_000_000, ["seeders"] = 500, ["leechers"] = 50, ["completed"] = 5000, ["files"] = 1, ["ctime"] = 1733400000 },
        new Dictionary<string, object> { ["t"] = 4, ["name"] = "Some.Movie.2024.720p.WEBRip-DEAD", ["c"] = 11, ["size"] = 2_000_000_000, ["seeders"] = 0, ["leechers"] = 1, ["completed"] = 3, ["files"] = 1, ["ctime"] = 1733400000 },
        new Dictionary<string, object> { ["t"] = 7, ["name"] = "The.Last.of.Us.S02E03.1080p.WEB-DL-GRP", ["c"] = "7", ["size"] = 2_000_000_000, ["seeders"] = 9, ["leechers"] = 1, ["completed"] = 3, ["files"] = 1, ["ctime"] = 1733400000 },
        new Dictionary<string, object> { ["t"] = 8, ["name"] = "Dune.Part.Two.2024.2160p.BluRay-GRP", ["c"] = 96, ["size"] = 2_000_000_000, ["seeders"] = 9, ["leechers"] = 1, ["completed"] = 3, ["files"] = 1, ["ctime"] = 1733400000 },
    ];

    private static readonly byte[] TorrentBytes = Encoding.ASCII.GetBytes("d8:announce3:foo4:infod4:name3:baree");

    [Fact]
    public async Task Search_builds_jackett_style_url_and_parses()
    {
        var fake = new FakeHttp().Route("t.json", Json(Rows));
        var td = new TorrentDayClient(new HttpClient(fake), "https://td.example", "uid=1; pass=x", "ua");
        var res = await td.SearchAsync("some movie", ["96", "11"], true, CancellationToken.None);
        Assert.Equal("https://td.example/t.json?96;11;q=some+movie;free=on", fake.Requests[0].Url);
        Assert.Equal("uid=1; pass=x", fake.Requests[0].Cookie);
        Assert.Equal([1, 2, 3, 4, 7, 8], res.Select(r => r.Id));
        Assert.True(res[1].Freeleech);
        Assert.False(res[0].Freeleech);
        Assert.Equal("movie", res[0].Kind);
        Assert.Equal("Movies/4K", res[0].CategoryLabel);
        Assert.Equal("tv", res[4].Kind);
    }

    [Fact]
    public async Task Expired_cookie_is_reported()
    {
        var fake = new FakeHttp().Route("t.json", _ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("/login.php", UriKind.Relative);
            return r;
        });
        var td = new TorrentDayClient(new HttpClient(fake), "https://td.example/", "c", "ua");
        var ex = await Assert.ThrowsAsync<TorrentDayException>(() => td.SearchAsync("x", null, false, CancellationToken.None));
        Assert.Contains("cookie", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_json_is_reported()
    {
        var fake = new FakeHttp().Route("t.json", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>cloudflare</html>") });
        var td = new TorrentDayClient(new HttpClient(fake), "https://td.example/", "c", "ua");
        var ex = await Assert.ThrowsAsync<TorrentDayException>(() => td.SearchAsync("x", null, false, CancellationToken.None));
        Assert.Contains("not JSON", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ranking_prefers_quality_and_buries_cams_and_dead()
    {
        var fake = new FakeHttp().Route("t.json", Json(Rows.Take(4).ToArray()));
        var td = new TorrentDayClient(new HttpClient(fake), "https://td.example/", "c", "ua");
        var ranked = Ranking.Rank(await td.SearchAsync("some movie", null, false, CancellationToken.None), ["2160p", "1080p", "720p"], 1);
        var ids = ranked.Select(r => r.Torrent.Id).ToList();
        Assert.DoesNotContain(4, ids); // zero seeders filtered
        Assert.Equal(3, ids[^1]); // cam last, flagged
        Assert.NotNull(ranked[^1].Warning);
        Assert.Equal(new HashSet<int> { 1, 2 }, ids.Take(2).ToHashSet());
        Assert.Contains("FREELEECH", ranked.First(r => r.Torrent.Id == 2).Tags);
    }

    [Theory]
    [InlineData("The.Last.of.Us.S02E03.1080p.WEB-DL.DDP5.1.x264-GRP", "The Last of Us")]
    [InlineData("Severance.S01.2160p.ATVP.WEB-DL-GRP", "Severance")]
    [InlineData("Doctor.Who.2005.S01E01.720p.BluRay-GRP", "Doctor Who (2005)")]
    [InlineData("Shogun.2024.S01E01.1080p.WEB.h264-GRP", "Shogun (2024)")]
    [InlineData("Some Show Season 3 Complete 1080p", "Some Show")]
    [InlineData("Mr.Robot.S04.COMPLETE.720p", "Mr Robot")]
    public void Series_name(string release, string expected) => Assert.Equal(expected, Naming.SeriesName(release));

    [Theory]
    [InlineData("Dune.Part.Two.2024.2160p.UHD.BluRay.REMUX.HDR-GRP", "Dune Part Two (2024)")]
    [InlineData("2001.A.Space.Odyssey.1968.1080p.BluRay.x264-GRP", "2001 A Space Odyssey (1968)")]
    [InlineData("Blade.Runner.2049.2017.1080p.WEB-DL-GRP", "Blade Runner 2049 (2017)")]
    [InlineData("Movie: With/Bad?Chars 1999 720p", "Movie WithBadChars (1999)")]
    [InlineData("../../etc 1999 720p", "etc (1999)")]
    public void Movie_name(string release, string expected) => Assert.Equal(expected, Naming.MovieName(release));

    [Fact]
    public async Task Grab_only_accepts_recent_results_and_files_into_title_folders()
    {
        var fake = new FakeHttp()
            .Route("t.json", Json(Rows))
            .Route("download.php/", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TorrentBytes) })
            .RTorrent("https://box.example/xmlrpc");
        var cfg = new PluginConfiguration
        {
            TdBaseUrl = "https://td.example/", TdCookie = "c", RtXmlRpcUrl = "https://box.example/xmlrpc", RtUsername = "u", RtPassword = "p",
            RtDirMovies = "/home/thrag/files/Movies", RtDirTv = "/home/thrag/files/Shows/",
        };
        var svc = new Tor2JellyService(new HttpClient(fake), () => cfg, new SearchCache());

        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.GrabAsync(7, CancellationToken.None));
        Assert.Empty(fake.RpcCalls);

        var ranked = await svc.SearchAsync("anything", false, null, CancellationToken.None);
        Assert.Equal(5, ranked.Count);

        var (_, tvDir) = await svc.GrabAsync(7, CancellationToken.None);
        Assert.Equal("/home/thrag/files/Shows/The Last of Us", tvDir);
        var (_, movieDir) = await svc.GrabAsync(8, CancellationToken.None);
        Assert.Equal("/home/thrag/files/Movies/Dune Part Two (2024)", movieDir);

        var hash = RTorrentClient.InfoHash(TorrentBytes);
        Assert.Equal(
            ["execute.throw", "load.raw", "d.open", "d.start", "d.resume"],
            fake.RpcCalls.Skip(fake.RpcCalls.Count - 5).Select(c => c.Method));
        Assert.Equal(["", "mkdir", "-p", "/home/thrag/files/Movies/Dune Part Two (2024)"], fake.RpcCalls[^5].Args);
        Assert.All(fake.RpcCalls.TakeLast(3), c => Assert.Equal([hash], c.Args));
        var call = fake.RpcCalls[^4];
        Assert.Equal("load.raw", call.Method);
        Assert.Equal(string.Empty, call.Args[0]);
        Assert.Equal(Convert.ToBase64String(TorrentBytes), call.Args[1]);
        Assert.Equal("d.directory.set=\"/home/thrag/files/Movies/Dune Part Two (2024)\"", call.Args[2]);
        Assert.Equal("d.custom1.set=\"tor2jelly\"", call.Args[3]);
        Assert.Equal("Basic dTpw", fake.Requests[^1].Authorization);
        Assert.Equal("0.9.8", await svc.PingRTorrentAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Movies_and_tv_filters_use_those_categories()
    {
        var fake = new FakeHttp().Route("t.json", Json([]));
        var cfg = new PluginConfiguration { TdBaseUrl = "https://td.example/", TdCookie = "c", TdCategories = "11,7" };
        var svc = new Tor2JellyService(new HttpClient(fake), () => cfg, new SearchCache());
        await svc.SearchAsync("x", false, "tv", CancellationToken.None);
        await svc.SearchAsync("x", false, null, CancellationToken.None);
        Assert.Contains(";7;", fake.Requests[0].Url, StringComparison.Ordinal);
        Assert.DoesNotContain(";96;", fake.Requests[0].Url, StringComparison.Ordinal);
        Assert.Equal("https://td.example/t.json?11;7;q=x", fake.Requests[1].Url);
    }

    [Fact]
    public void Info_hash_matches_python_version()
    {
        // Value from the Python service's info_hash() for the same bytes.
        Assert.Equal("444AD1DBC3ED04D8187A6D807A5DC581225B1308", RTorrentClient.InfoHash(TorrentBytes));
        Assert.Throws<RTorrentException>(() => RTorrentClient.InfoHash(Encoding.ASCII.GetBytes("d3:foo3:bare")));
    }

    [Fact]
    public async Task RTorrent_fault_is_reported()
    {
        var fake = new FakeHttp().Route("xmlrpc", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<?xml version=\"1.0\"?><methodResponse><fault><value><struct><member><name>faultCode</name><value><int>-501</int></value></member><member><name>faultString</name><value><string>Bad torrent</string></value></member></struct></value></fault></methodResponse>"),
        });
        var rt = new RTorrentClient(new HttpClient(fake), "https://box.example/xmlrpc", "u", "p");
        var ex = await Assert.ThrowsAsync<RTorrentException>(() => rt.AddAsync(TorrentBytes, string.Empty, string.Empty, true, CancellationToken.None));
        Assert.Contains("Bad torrent", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_tag_is_added_once_before_body_end()
    {
        var html = "<html><head></head><body><div></div></body></html>";
        var once = WebAssets.InjectInto(html);
        Assert.Contains("<script data-tor2jelly src=\"../Tor2Jelly/ClientScript?v=" + WebAssets.ScriptVersion + "\" defer></script></body>", once, StringComparison.Ordinal);
        Assert.Same(once, WebAssets.InjectInto(once));
        Assert.Equal("no body", WebAssets.InjectInto("no body"));
        Assert.Contains("Tor2Jelly", WebAssets.Script, StringComparison.Ordinal);
        Assert.Contains("ClientScript", WebAssets.Page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET", "/web/", true)]
    [InlineData("GET", "/web/index.html", true)]
    [InlineData("GET", "/jellyfin/web/index.html", true)]
    [InlineData("GET", "/web/main.bundle.js", false)]
    [InlineData("POST", "/web/index.html", false)]
    [InlineData("GET", "/Items", false)]
    public void Index_requests_are_detected(string method, string path, bool expected)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        Assert.Equal(expected, IndexHtmlStartupFilter.IsIndexRequest(ctx.Request));
    }

    [Fact]
    public void File_transformation_callback_injects()
    {
        var result = FileTransformationRegistration.TransformIndexHtml(new TransformPayload { Contents = "<body></body>" });
        Assert.Contains("data-tor2jelly", result, StringComparison.Ordinal);
    }

    private static Func<HttpRequestMessage, HttpResponseMessage> Json(object[] rows) =>
        _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(rows)) };

    private sealed record Seen(string Url, string? Cookie, string? Authorization);

    private sealed record RpcCall(string Method, List<string> Args);

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly List<(string Prefix, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];

        public List<Seen> Requests { get; } = [];

        public List<RpcCall> RpcCalls { get; } = [];

        public FakeHttp Route(string contains, Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _routes.Add((contains, respond));
            return this;
        }

        public FakeHttp RTorrent(string url) => Route(url, req =>
        {
            var doc = XDocument.Parse(req.Content!.ReadAsStringAsync().Result);
            var method = doc.Root!.Element("methodName")!.Value;
            RpcCalls.Add(new RpcCall(method, doc.Descendants("value").Select(v => v.Value).ToList()));
            var value = method == "system.client_version" ? "<string>0.9.8</string>" : "<i4>0</i4>";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<?xml version=\"1.0\"?><methodResponse><params><param><value>{value}</value></param></params></methodResponse>"),
            };
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(new Seen(
                url,
                request.Headers.TryGetValues("Cookie", out var c) ? c.First() : null,
                request.Headers.Authorization?.ToString()));
            foreach (var (prefix, respond) in _routes)
            {
                if (url.Contains(prefix, StringComparison.Ordinal))
                {
                    return Task.FromResult(respond(request));
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}

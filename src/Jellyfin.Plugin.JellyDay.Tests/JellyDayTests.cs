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
using Jellyfin.Plugin.JellyDay.Configuration;
using Jellyfin.Plugin.JellyDay.Core;
using Jellyfin.Plugin.JellyDay.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Jellyfin.Plugin.JellyDay.Tests;

public class JellyDayTests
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
        var svc = new JellyDayService(new HttpClient(fake), () => cfg, new SearchCache());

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
        Assert.Equal("d.custom1.set=\"jelly-day\"", call.Args[3]);
        Assert.Equal(4, call.Args.Count); // no user given: no d.custom.set
        Assert.Equal("Basic dTpw", fake.Requests[^1].Authorization);
        Assert.Equal("0.9.8", await svc.PingRTorrentAsync(CancellationToken.None));
    }

    [Fact]
    public void Web_script_stays_on_while_either_web_feature_is_on()
    {
        Assert.False(new PluginConfiguration().ShowInJellyfinSearch); // off unless an admin turns it on
        Assert.True(new PluginConfiguration { InjectWebButton = false, ShowInJellyfinSearch = true }.NeedsWebScript);
        Assert.True(new PluginConfiguration { ShowInJellyfinSearch = false }.NeedsWebScript);
        Assert.False(new PluginConfiguration { InjectWebButton = false, ShowInJellyfinSearch = false }.NeedsWebScript);
    }

    [Fact]
    public async Task Movies_and_tv_filters_use_those_categories()
    {
        var fake = new FakeHttp().Route("t.json", Json([]));
        var cfg = new PluginConfiguration { TdBaseUrl = "https://td.example/", TdCookie = "c", TdCategories = "11,7" };
        var svc = new JellyDayService(new HttpClient(fake), () => cfg, new SearchCache());
        await svc.SearchAsync("x", false, "tv", CancellationToken.None);
        await svc.SearchAsync("x", false, null, CancellationToken.None);
        Assert.Contains(";7;", fake.Requests[0].Url, StringComparison.Ordinal);
        Assert.DoesNotContain(";96;", fake.Requests[0].Url, StringComparison.Ordinal);
        Assert.Equal("https://td.example/t.json?11;7;q=x", fake.Requests[1].Url);
    }

    [Fact]
    public async Task Gzipped_search_results_without_a_header_are_unpacked()
    {
        byte[] Gzip(string text)
        {
            using var ms = new System.IO.MemoryStream();
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal))
            {
                gz.Write(Encoding.UTF8.GetBytes(text));
            }

            return ms.ToArray();
        }

        var packed = Gzip("[{\"t\":5,\"c\":\"7\",\"name\":\"Breaking.Bad.S05\",\"size\":10,\"seeders\":9}]");
        var fake = new FakeHttp().Route("t.json", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(packed) });
        var cfg = new PluginConfiguration { TdBaseUrl = "https://td.example/", TdCookie = "c" };
        var svc = new JellyDayService(new HttpClient(fake), () => cfg, new SearchCache());
        var ranked = await svc.SearchAsync("breaking bad", false, null, CancellationToken.None);
        Assert.Equal("Breaking.Bad.S05", Assert.Single(ranked).Torrent.Name);
    }

    [Fact]
    public void Search_results_with_php_style_escapes_still_parse()
    {
        // As TorrentDay sends it: \' for an apostrophe, next to valid escapes that must survive.
        var json = "[{\"t\":1,\"c\":\"7\",\"name\":\"Breaking.Bad.Walt\\'s.Story \\\"Cut\\\" C:\\\\x\\\\'y \\u00e9\"}]";
        var results = TorrentDayClient.ParseResults(Encoding.UTF8.GetBytes(json));
        Assert.Equal("Breaking.Bad.Walt's.Story \"Cut\" C:\\x\\'y \u00e9", Assert.Single(results).Name);
    }

    [Fact]
    public void Search_results_with_bad_bytes_or_control_characters_still_parse()
    {
        var json = "[{\"t\":1,\"c\":\"7\",\"name\":\"Breaking.Bad.S01\tCOMPLETE\",\"size\":10,\"seeders\":5},"
            + "{\"t\":2,\"c\":\"7\",\"name\":\"Breaking.Bad.S02 \u0001X\",\"size\":10,\"seeders\":3}]";
        var bytes = Encoding.UTF8.GetBytes(json).ToList();
        bytes.InsertRange(json.IndexOf("S02", StringComparison.Ordinal), new byte[] { 0xE9, 0x20 }); // a stray Latin-1 byte
        var results = TorrentDayClient.ParseResults(bytes.ToArray());
        Assert.Equal([1, 2], results.Select(r => r.Id));
        Assert.Equal("Breaking.Bad.S01 COMPLETE", results[0].Name);

        var html = Assert.Throws<TorrentDayException>(() => TorrentDayClient.ParseResults(Encoding.UTF8.GetBytes("<!DOCTYPE html><title>Just a moment...</title>")));
        Assert.Contains("Just a moment", html.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Breaking Bad s01-s05 2160p uhd", "series", 1, 5, null, null)]
    [InlineData("The Bad Guys Breaking In S01-2 1080p 10bit WEBRip", "series", 1, 2, null, null)]
    [InlineData("Breaking Bad S05 2160p NF WEB-DL DDP5 1 HEVC DUAL-PD", "season", 5, null, null, null)]
    [InlineData("Breaking Bad 2008 S03 REPACK1080p BluRay 10bit", "season", 3, null, null, null)]
    [InlineData("Breaking Bad S00 1080p DD2 0 AVC REMUX-FraMeSToR", "season", 0, null, null, null)]
    [InlineData("Breaking Bad S05E13 To'hajiilee 2160p NF WEB-DL", "episode", 5, null, 13, null)]
    [InlineData("Show.Name.S01E01-E03.720p", "episode", 1, null, 1, 3)]
    [InlineData("Show.Name.S01E01E02.720p", "episode", 1, null, 1, 2)]
    [InlineData("Breaking.Bad.S04E07.720p.HDTV.x264-GRP", "episode", 4, null, 7, null)]
    [InlineData("Show.S02E05.1080i.HDTV", "episode", 2, null, 5, null)]
    [InlineData("Show.Name.2x05.HDTV", "episode", 2, null, 5, null)]
    [InlineData("Show Name Season 4 1080p", "season", 4, null, null, null)]
    [InlineData("Show Name Complete Series 1080p", "series", null, null, null, null)]
    public void Episode_numbers_are_read_from_release_names(string name, string pack, int? season, int? seasonEnd, int? episode, int? episodeEnd)
    {
        var e = Naming.Episode(name);
        Assert.Equal(pack, e.Pack);
        Assert.Equal(season, e.Season);
        Assert.Equal(seasonEnd, e.SeasonEnd);
        Assert.Equal(episode, e.Episode);
        Assert.Equal(episodeEnd, e.EpisodeEnd);
    }

    [Fact]
    public void Tv_results_are_grouped_series_first_then_seasons_down_and_episodes_up()
    {
        Ranked R(int id, string name, string kind, int? tmdb) =>
            new(new Torrent(id, name, "14", "TV/Packs", kind, 1, 1, 0, 0, 1, DateTimeOffset.UnixEpoch, false, null, tmdb), 0, null, [], null);
        var ranked = new List<Ranked>
        {
            R(1, "Breaking Bad S04 REPACK 2160p NF WEB-DL", "tv", 1396),
            R(2, "Dune Part Two 2024 2160p", "movie", 693134),
            R(3, "Breaking Bad S05E03 Hazard Pay 1080p", "tv", 1396),
            R(4, "Breaking Bad s01-s05 2160p uhd", "tv", 1396),
            R(5, "Breaking Bad S05E01 Live Free or Die 1080p", "tv", 1396),
            R(6, "Breaking Bad S05 2160p", "tv", 1396),
            R(7, "Breaking.Bad.2008.S05E01.720p", "tv", null),
            R(8, "Breaking Bad S04E07 Problem Dog 2160p", "tv", 1396),
        };
        var order = ResultOrder.Arrange(ranked);
        Assert.Equal([4, 6, 5, 3, 1, 8, 2, 7], order.Select(p => p.Result.Torrent.Id));
        Assert.Equal("tv:1396", order[0].Group);
        Assert.Equal("movie:693134", order[6].Group);
        Assert.Equal("Breaking Bad", order[^1].Title.Replace(" (2008)", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void Identical_listings_collapse_into_one_with_copies()
    {
        Ranked R(int id, string name, string kind, int seeders) =>
            new(new Torrent(id, name, "14", "TV", kind, 1, seeders, 0, 0, 1, DateTimeOffset.UnixEpoch, false, null, kind == "tv" ? 1396 : 603), 0, Ranking.ResolutionOf(name), [], null);
        var ranked = new List<Ranked>
        {
            R(1, "Breaking.Bad.S05E01.1080p.BluRay.x264-AAA", "tv", 10),
            R(2, "Breaking.Bad.S05E01.1080p.WEB-DL.x264-BBB", "tv", 50),
            R(3, "Breaking.Bad.S05E01.720p.HDTV-CCC", "tv", 5),
            R(4, "Breaking Bad S05E02 1080p", "tv", 5),
            R(5, "The.Matrix.1999.1080p.BluRay-AAA", "movie", 9),
            R(6, "The Matrix 1999 1080p WEB", "movie", 30),
            R(7, "Breaking.Bad.S05E01.1080p.AMZN.WEB-DL-DDD", "tv", 70),
            R(8, "The.Matrix.1999.2160p.UHD", "movie", 3),
        };
        var unique = ResultOrder.Unique(ranked, 25);
        Assert.Equal([1, 3, 4, 5, 8], unique.Select(p => p.Result.Torrent.Id));
        Assert.Equal([7, 2], unique[0].Copies.Select(p => p.Result.Torrent.Id)); // most seeders first
        Assert.Equal([6], unique[3].Copies.Select(p => p.Result.Torrent.Id));
        Assert.Empty(unique[1].Copies);

        // The limit counts titles, best first, and keeps all of a title's listings.
        Assert.Equal([1, 3, 4], ResultOrder.Unique(ranked, 1).Select(p => p.Result.Torrent.Id));
    }

    [Fact]
    public void Posters_are_requested_small()
    {
        Assert.Equal("https://image.tmdb.org/t/p/w342/abc.jpg", MetadataLookup.SmallPoster("https://image.tmdb.org/t/p/original/abc.jpg"));
        Assert.Null(MetadataLookup.SmallPoster(null));
    }

    [Fact]
    public void Info_hash_matches_python_version()
    {
        // Value from the Python service's info_hash() for the same bytes.
        Assert.Equal("444AD1DBC3ED04D8187A6D807A5DC581225B1308", RTorrentClient.InfoHash(TorrentBytes));
        Assert.Throws<RTorrentException>(() => RTorrentClient.InfoHash(Encoding.ASCII.GetBytes("d3:foo3:bare")));
    }

    [Fact]
    public async Task Downloads_lists_only_our_label_with_status()
    {
        static string Row(string hash, string name, string label, string user, long size, long done, long down, int state, int active, int complete, string msg = "")
            => "<value><array><data>" + string.Concat(new object[] { hash, name, label, user, size, done, down, 0, state, active, complete, 0, msg, "/home/thrag/files/Shows/X", 1733400000 }
                .Select(v => v is string str ? $"<value><string>{str}</string></value>" : $"<value><i8>{v}</i8></value>")) + "</data></array></value>";
        var body = "<?xml version=\"1.0\"?><methodResponse><params><param><value><array><data>"
            + Row("A", "Show.S01E01", "jelly-day", "kid", 1000, 250, 100, 1, 1, 0)
            + Row("B", "Movie.2024", "jelly-day", "", 1000, 1000, 0, 1, 1, 1)
            + Row("C", "Other.Thing", "manual", "", 1000, 10, 0, 1, 1, 0)
            + Row("D", "Paused.One", "jelly-day", "kid", 1000, 10, 0, 1, 0, 0, "Tracker: timed out")
            + "</data></array></value></param></params></methodResponse>";
        string? sent = null;
        var fake = new FakeHttp().Route("xmlrpc", req =>
        {
            sent = req.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        var cfg = new PluginConfiguration { RtXmlRpcUrl = "https://box.example/xmlrpc", RtUsername = "u", RtPassword = "p" };
        var svc = new JellyDayService(new HttpClient(fake), () => cfg, new SearchCache());
        var list = await svc.ListDownloadsAsync(CancellationToken.None);
        Assert.Contains("<methodName>d.multicall2</methodName>", sent, StringComparison.Ordinal);
        Assert.Contains("d.custom=jd_user", sent, StringComparison.Ordinal);
        // Unfinished first (same start time here, so by name), finished last; the "manual" label is left out.
        Assert.Equal(["Paused.One", "Show.S01E01", "Movie.2024"], list.Select(d => d.Name));
        Assert.Equal(["Paused", "Downloading", "Seeding"], list.Select(d => d.Status));
        Assert.Equal("kid", list[1].RequestedBy);
        Assert.Equal("Tracker: timed out", list[0].Message);
        var dto = Api.DownloadDto.From(list[1]);
        Assert.Equal(0.25, dto.Progress);
        Assert.Equal(7, dto.Eta);
    }

    [Fact]
    public async Task Changing_the_label_moves_torrents_with_the_old_label()
    {
        var calls = new List<string>();
        var fake = new FakeHttp().Route("xmlrpc", req =>
        {
            var doc = XDocument.Parse(req.Content!.ReadAsStringAsync().Result);
            var method = doc.Root!.Element("methodName")!.Value;
            calls.Add(method + " " + string.Join(",", doc.Descendants("value").Select(v => v.Value)));
            var value = method == "d.multicall2"
                ? "<array><data>" + string.Concat(new[] { ("A", "old-label"), ("B", "manual"), ("C", "old%2Dlabel"), ("D", "jelly-day") }
                    .Select(r => $"<value><array><data><value><string>{r.Item1}</string></value><value><string>{r.Item2}</string></value></data></array></value>")) + "</data></array>"
                : "<i4>0</i4>";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<?xml version=\"1.0\"?><methodResponse><params><param><value>{value}</value></param></params></methodResponse>"),
            };
        });
        var cfg = new PluginConfiguration { RtXmlRpcUrl = "https://box.example/xmlrpc", RtLabel = "jelly-day" };
        var svc = new JellyDayService(new HttpClient(fake), () => cfg, new SearchCache());

        Assert.Equal(2, await svc.MoveToCurrentLabelAsync("old-label", CancellationToken.None));
        Assert.Equal(["d.multicall2 ,main,d.hash=,d.custom1=", "d.custom1.set A,jelly-day", "d.custom1.set C,jelly-day"], calls);

        calls.Clear();
        Assert.Equal(0, await svc.MoveToCurrentLabelAsync("Jelly-Day", CancellationToken.None)); // same label: nothing to do
        Assert.Empty(calls);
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
        Assert.Contains("<script data-jelly-day src=\"../JellyDay/ClientScript?v=" + WebAssets.ScriptVersion + "\" defer></script></body>", once, StringComparison.Ordinal);
        Assert.Same(once, WebAssets.InjectInto(once));
        Assert.Equal("no body", WebAssets.InjectInto("no body"));
        Assert.Contains("JellyDay", WebAssets.Script, StringComparison.Ordinal);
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
        Assert.Contains("data-jelly-day", result, StringComparison.Ordinal);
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

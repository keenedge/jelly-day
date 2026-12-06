using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyDay.Configuration;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>Glue: search + rank, then grab and send to rtorrent.</summary>
public class JellyDayService
{
    private static readonly TimeSpan RecentLifetime = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http;
    private readonly Func<PluginConfiguration> _config;
    private readonly SearchCache _cache;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, Task<List<Torrent>> Results)> _recent = new();

    /// <summary>Initializes a new instance of the <see cref="JellyDayService"/> class.</summary>
    /// <param name="cache">Recent search results.</param>
    public JellyDayService(SearchCache cache)
        : this(
            new HttpClient(
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false, // a redirect to login.php means the cookie expired
                    UseCookies = false, // we send the admin's Cookie header as-is
                    AutomaticDecompression = DecompressionMethods.All,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                }),
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            cache)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="JellyDayService"/> class.</summary>
    /// <param name="http">HttpClient for TorrentDay and rtorrent.</param>
    /// <param name="config">Reads the current configuration.</param>
    /// <param name="cache">Recent search results.</param>
    internal JellyDayService(HttpClient http, Func<PluginConfiguration> config, SearchCache cache)
    {
        _http = http;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan; // per-call timeouts instead
        _config = config;
        _cache = cache;
    }

    /// <summary>Gets the current configuration.</summary>
    public PluginConfiguration Config => _config();

    /// <summary>Gets a value indicating whether TorrentDay is configured.</summary>
    public bool CanSearch => !string.IsNullOrWhiteSpace(Config.TdCookie);

    /// <summary>Gets a value indicating whether rtorrent is configured.</summary>
    public bool CanSend => !string.IsNullOrWhiteSpace(Config.RtXmlRpcUrl);

    /// <summary>Searches and ranks.</summary>
    /// <param name="query">Search text.</param>
    /// <param name="freeleechOnly">Only freeleech.</param>
    /// <param name="type">"movies", "tv", or anything else for the configured categories.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Best first.</returns>
    public async Task<List<Ranked>> SearchAsync(string query, bool freeleechOnly, string? type, CancellationToken ct)
    {
        var cfg = Config;
        var categories = type switch
        {
            "movies" => KindCategories("movie"),
            "tv" => KindCategories("tv"),
            _ => SplitList(cfg.TdCategories),
        };
        var results = await RecentSearchAsync(cfg, query, categories, freeleechOnly).ConfigureAwait(false);
        _cache.Remember(results);
        return Ranking.Rank(results, SplitList(cfg.PreferResolutions), cfg.MinSeeders, cfg.MaxResults);
    }

    /// <summary>Works out where a release should be downloaded to.</summary>
    /// <param name="kind">movie, tv or other.</param>
    /// <param name="releaseName">Release name.</param>
    /// <returns>Movies -> RtDirMovies/&lt;Movie (Year)&gt;, TV -> RtDirTv/&lt;Series Name&gt;, else RtDirDefault.</returns>
    public string DirectoryFor(string kind, string releaseName)
    {
        var cfg = Config;
        if (kind == "movie" && !string.IsNullOrWhiteSpace(cfg.RtDirMovies))
        {
            return string.IsNullOrEmpty(releaseName) ? cfg.RtDirMovies : Join(cfg.RtDirMovies, Naming.MovieName(releaseName, cfg.MovieFolderYear));
        }

        if (kind == "tv" && !string.IsNullOrWhiteSpace(cfg.RtDirTv))
        {
            return string.IsNullOrEmpty(releaseName) ? cfg.RtDirTv : Join(cfg.RtDirTv, Naming.SeriesName(releaseName));
        }

        return cfg.RtDirDefault;
    }

    /// <summary>Downloads a torrent from a recent search and sends it to rtorrent.</summary>
    /// <param name="torrentId">Torrent id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The torrent and the folder it was sent to.</returns>
    public Task<(Torrent Torrent, string Directory)> GrabAsync(int torrentId, CancellationToken ct) => GrabAsync(torrentId, string.Empty, ct);

    /// <summary>Downloads a torrent from a recent search and sends it to rtorrent.</summary>
    /// <param name="torrentId">Torrent id.</param>
    /// <param name="requestedBy">Jellyfin username, shown on the Downloads tab.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The torrent and the folder it was sent to.</returns>
    public async Task<(Torrent Torrent, string Directory)> GrabAsync(int torrentId, string requestedBy, CancellationToken ct)
    {
        var t = _cache.Find(torrentId) ?? throw new KeyNotFoundException("That result is too old. Search again and pick it from the new list.");
        var cfg = Config;
        var rt = RTorrent(cfg); // fail on missing rtorrent settings before downloading anything
        var data = await TorrentDay(cfg).DownloadAsync(t.Id, ct).ConfigureAwait(false);
        var directory = DirectoryFor(t.Kind, t.Name);
        await rt.AddAsync(data, directory, cfg.RtLabel, true, requestedBy, ct).ConfigureAwait(false);
        return (t, string.IsNullOrEmpty(directory) ? "rtorrent's default folder" : directory);
    }

    /// <summary>Lists the torrents Jelly Day sent (everything with its label), newest first.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Downloads.</returns>
    public async Task<List<Download>> ListDownloadsAsync(CancellationToken ct)
    {
        var cfg = Config;
        var label = string.IsNullOrWhiteSpace(cfg.RtLabel) ? "jelly-day" : cfg.RtLabel;
        var all = await RTorrent(cfg).ListAsync(label, ct).ConfigureAwait(false);
        return all.OrderBy(d => d.Complete).ThenByDescending(d => d.StartedAt).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Moves torrents from an earlier label to the label in the current settings.</summary>
    /// <param name="previousLabel">The label they have now.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>How many were moved.</returns>
    public Task<int> MoveToCurrentLabelAsync(string previousLabel, CancellationToken ct)
    {
        var cfg = Config;
        var label = string.IsNullOrWhiteSpace(cfg.RtLabel) ? "jelly-day" : cfg.RtLabel;
        if (string.IsNullOrWhiteSpace(previousLabel) || string.Equals(previousLabel.Trim(), label, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(0);
        }

        return RTorrent(cfg).RelabelAsync(previousLabel.Trim(), label, ct);
    }

    /// <summary>Checks the rtorrent connection.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>rtorrent's version.</returns>
    public Task<string> PingRTorrentAsync(CancellationToken ct) => RTorrent(Config).PingAsync(ct);

    // The same search within two minutes (Jellyfin's search page and the Jelly Day screen, retyping, the TV
    // re-rendering) reuses TorrentDay's answer, and identical searches running at once share one request.
    private async Task<List<Torrent>> RecentSearchAsync(PluginConfiguration cfg, string query, List<string> categories, bool freeleechOnly)
    {
        var key = string.Join('|', query.ToLowerInvariant(), string.Join(',', categories), freeleechOnly, cfg.TdBaseUrl, cfg.TdCookie.GetHashCode(StringComparison.Ordinal));
        var now = DateTimeOffset.UtcNow;
        foreach (var old in _recent.Where(kv => now - kv.Value.At > RecentLifetime).Select(kv => kv.Key).ToList())
        {
            _recent.TryRemove(old, out _);
        }

        var entry = _recent.GetOrAdd(key, _ => (now, TorrentDay(cfg).SearchAsync(query, categories, freeleechOnly, CancellationToken.None)));
        try
        {
            return await entry.Results.ConfigureAwait(false);
        }
        catch
        {
            _recent.TryRemove(key, out _); // don't keep failures
            throw;
        }
    }

    private static string Join(string dir, string name) => dir.TrimEnd('/') + "/" + name;

    private static List<string> SplitList(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static List<string> KindCategories(string kind) =>
        TorrentDayClient.Categories.Where(kv => kv.Value.Kind == kind).Select(kv => kv.Key).ToList();

    private TorrentDayClient TorrentDay(PluginConfiguration cfg) => new(_http, cfg.TdBaseUrl, cfg.TdCookie, cfg.TdUserAgent);

    private RTorrentClient RTorrent(PluginConfiguration cfg) => new(_http, cfg.RtXmlRpcUrl, cfg.RtUsername, cfg.RtPassword);
}

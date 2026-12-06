using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>Poster, title and description for a show or film, as shown on search result cards.</summary>
/// <param name="Title">Name.</param>
/// <param name="Year">First year, if known.</param>
/// <param name="Poster">Poster image URL (small size), if any.</param>
/// <param name="Overview">Description, if any.</param>
public sealed record MediaInfo(string? Title, int? Year, string? Poster, string? Overview);

/// <summary>
/// Looks shows and films up through Jellyfin's own metadata providers (TMDb), by the TMDb id TorrentDay sends
/// with each result, so no extra API key is needed. Answers are cached for a day.
/// </summary>
public partial class MetadataLookup
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private readonly IProviderManager _providers;
    private readonly ILogger<MetadataLookup> _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Task<MediaInfo?> Info)> _cache = new();

    /// <summary>Initializes a new instance of the <see cref="MetadataLookup"/> class.</summary>
    /// <param name="providers">Jellyfin's provider manager.</param>
    /// <param name="logger">Logger.</param>
    public MetadataLookup(IProviderManager providers, ILogger<MetadataLookup> logger)
    {
        _providers = providers;
        _logger = logger;
    }

    /// <summary>Looks up several keys such as "tv:1396" or "movie:603".</summary>
    /// <param name="keys">Keys.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Found entries by key.</returns>
    public async Task<Dictionary<string, MediaInfo>> LookupAsync(IEnumerable<string> keys, CancellationToken ct)
    {
        var wanted = keys.Where(k => KeyPattern().IsMatch(k)).Distinct(StringComparer.Ordinal).Take(25).ToList();
        var now = DateTimeOffset.UtcNow;
        var tasks = wanted.ToDictionary(k => k, k =>
        {
            var entry = _cache.AddOrUpdate(
                k,
                key => (now, FetchAsync(key)),
                (key, old) => Stale(old, now) ? (now, FetchAsync(key)) : old);
            return entry.Info;
        });

        var result = new Dictionary<string, MediaInfo>(StringComparer.Ordinal);
        foreach (var (key, task) in tasks)
        {
            try
            {
                var info = await task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                if (info is not null)
                {
                    result[key] = info;
                }
            }
            catch (TimeoutException)
            {
            }
        }

        return result;
    }

    // Keep answers a day, but retry a miss (TMDb down, no network) after ten minutes.
    private static bool Stale((DateTimeOffset At, Task<MediaInfo?> Info) old, DateTimeOffset now) =>
        now - old.At > Lifetime
        || old.Info.IsFaulted
        || (old.Info.IsCompletedSuccessfully && old.Info.Result is null && now - old.At > TimeSpan.FromMinutes(10));

    /// <summary>Asks for a smaller TMDb image than Jellyfin's default "original" (cards are small).</summary>
    /// <param name="url">Poster URL.</param>
    /// <returns>The w342 version of a TMDb image URL; other URLs unchanged.</returns>
    internal static string? SmallPoster(string? url) =>
        string.IsNullOrEmpty(url) ? null : TmdbSize().Replace(url, "/t/p/w342/");

    [GeneratedRegex(@"^(tv|movie):\d{1,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"/t/p/[a-z0-9]+/", RegexOptions.CultureInvariant)]
    private static partial Regex TmdbSize();

    private async Task<MediaInfo?> FetchAsync(string key)
    {
        var kind = key[..key.IndexOf(':', StringComparison.Ordinal)];
        var id = key[(kind.Length + 1)..];
        try
        {
            IEnumerable<RemoteSearchResult> found;
            if (kind == "tv")
            {
                var info = new SeriesInfo();
                info.SetProviderId(MetadataProvider.Tmdb, id);
                found = await _providers.GetRemoteSearchResults<Series, SeriesInfo>(
                    new RemoteSearchQuery<SeriesInfo> { SearchInfo = info, IncludeDisabledProviders = true, SearchProviderName = "TheMovieDb" },
                    CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                var info = new MovieInfo();
                info.SetProviderId(MetadataProvider.Tmdb, id);
                found = await _providers.GetRemoteSearchResults<Movie, MovieInfo>(
                    new RemoteSearchQuery<MovieInfo> { SearchInfo = info, IncludeDisabledProviders = true, SearchProviderName = "TheMovieDb" },
                    CancellationToken.None).ConfigureAwait(false);
            }

            var r = found.FirstOrDefault();
            return r is null ? null : new MediaInfo(r.Name, r.ProductionYear, SmallPoster(r.ImageUrl), r.Overview);
        }
        catch (Exception ex)
        {
            _logger.LogInformation("Jelly Day could not look up {Key}: {Message}", key, ex.Message);
            return null;
        }
    }
}

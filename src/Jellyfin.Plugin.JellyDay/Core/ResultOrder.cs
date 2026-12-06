using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>Season and episode numbers read from a release name.</summary>
/// <param name="Season">First (or only) season.</param>
/// <param name="SeasonEnd">Last season, for multi-season packs.</param>
/// <param name="Episode">First (or only) episode; null for a season pack.</param>
/// <param name="EpisodeEnd">Last episode, for multi-episode releases.</param>
/// <param name="CompleteSeries">Whether it covers the whole series (S01-S05, "Complete").</param>
public sealed record EpisodeInfo(int? Season, int? SeasonEnd, int? Episode, int? EpisodeEnd, bool CompleteSeries)
{
    /// <summary>Gets "series", "season", "episode", or null when nothing was recognised.</summary>
    public string? Pack => CompleteSeries ? "series" : Episode is not null ? "episode" : Season is not null ? "season" : null;
}

/// <summary>A ranked result with what the results list needs to group it.</summary>
/// <param name="Result">The ranked torrent.</param>
/// <param name="Title">Series or movie name.</param>
/// <param name="Group">Grouping key: the TMDb id when known, else the title.</param>
/// <param name="Episode">Season/episode info (TV only).</param>
public sealed record Placed(Ranked Result, string Title, string Group, EpisodeInfo? Episode);

/// <summary>Orders search results for display.</summary>
public static class ResultOrder
{
    /// <summary>
    /// Groups results by show or film, groups in order of their best result. Within a TV show: complete-series
    /// packs first, then seasons from the highest down, each season's packs before its episodes, episodes in
    /// ascending order. Equal places keep their ranking order.
    /// </summary>
    /// <param name="ranked">Results, best first.</param>
    /// <returns>Display order.</returns>
    public static List<Placed> Arrange(IReadOnlyList<Ranked> ranked)
    {
        var placed = ranked.Select(Place).ToList();
        var groupRank = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in placed)
        {
            groupRank.TryAdd(p.Group, groupRank.Count);
        }

        return placed
            .Select((p, rank) => (p, rank))
            .OrderBy(x => groupRank[x.p.Group])
            .ThenBy(x => Bucket(x.p.Episode))
            .ThenByDescending(x => x.p.Episode?.CompleteSeries == false ? x.p.Episode.Season ?? -1 : 0)
            .ThenBy(x => x.p.Episode?.Episode ?? -1)
            .ThenBy(x => x.rank)
            .Select(x => x.p)
            .ToList();
    }

    private static int Bucket(EpisodeInfo? e) => e is null ? 1 : e.CompleteSeries ? 0 : e.Season is null ? 2 : 1;

    private static Placed Place(Ranked r)
    {
        var t = r.Torrent;
        if (t.Kind == "tv")
        {
            var title = Naming.SeriesName(t.Name);
            var group = t.Tmdb is > 0 ? "tv:" + t.Tmdb : "tv-name:" + Naming.TitleKey(title);
            return new Placed(r, title, group, Naming.Episode(t.Name));
        }

        if (t.Kind == "movie")
        {
            var title = Naming.MovieName(t.Name);
            var group = t.Tmdb is > 0 ? "movie:" + t.Tmdb : "movie-name:" + Naming.TitleKey(title);
            return new Placed(r, title, group, null);
        }

        return new Placed(r, t.Name, "item:" + t.Id, null);
    }
}

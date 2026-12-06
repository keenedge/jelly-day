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
public sealed record Placed(Ranked Result, string Title, string Group, EpisodeInfo? Episode)
{
    /// <summary>Gets the copies of the same release (same title, quality, season and episode), most seeders first.</summary>
    public IReadOnlyList<Placed> Copies { get; init; } = [];

    /// <summary>Gets what makes a listing unique: title, quality (resolution), season and episode.</summary>
    public string UniqueKey =>
        Group.StartsWith("item:", StringComparison.Ordinal)
            ? "item:" + Naming.TitleKey(Result.Torrent.Name) + "|" + Result.Resolution
            : string.Join('|', Group, Result.Resolution ?? "?", Episode?.Pack, Episode?.Season, Episode?.SeasonEnd, Episode?.Episode, Episode?.EpisodeEnd);
}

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

    /// <summary>
    /// Keeps one listing per title, quality, season and episode (the best-ranked copy, with the others in
    /// <see cref="Placed.Copies"/>), keeps every listing of the best <paramref name="limit"/> titles, and arranges them.
    /// </summary>
    /// <param name="ranked">Results, best first.</param>
    /// <param name="limit">How many titles (shows or films) to keep.</param>
    /// <returns>Unique listings, arranged as by <see cref="Arrange"/>.</returns>
    public static List<Placed> Unique(IReadOnlyList<Ranked> ranked, int limit)
    {
        var byKey = new Dictionary<string, List<Placed>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var p in ranked.Select(Place))
        {
            var key = p.UniqueKey;
            if (!byKey.TryGetValue(key, out var list))
            {
                byKey[key] = list = [];
                order.Add(key);
            }

            list.Add(p);
        }

        var titles = order.Select(k => byKey[k][0].Group).Distinct(StringComparer.Ordinal).Take(Math.Max(1, limit)).ToHashSet(StringComparer.Ordinal);
        var kept = order.Select(k => byKey[k]).Where(l => titles.Contains(l[0].Group)).ToList();
        var copies = kept.ToDictionary(
            l => l[0].Result.Torrent.Id,
            l => (IReadOnlyList<Placed>)l.Skip(1).OrderByDescending(c => c.Result.Torrent.Seeders).ToList());
        return Arrange(kept.Select(l => l[0].Result).ToList())
            .Select(p => p with { Copies = copies[p.Result.Torrent.Id] })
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

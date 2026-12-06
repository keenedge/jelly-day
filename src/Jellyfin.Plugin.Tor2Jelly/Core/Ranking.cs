using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Tor2Jelly.Core;

/// <summary>Curates and ranks search results so the best choices float to the top.</summary>
public static partial class Ranking
{
    private static readonly (string Key, double Bonus)[] GoodSource =
    [
        ("remux", 3.0), ("bluray", 2.0), ("blu-ray", 2.0), ("web-dl", 2.0), ("webrip", 1.0), ("hdtv", 0.5),
    ];

    private static readonly (Regex Pattern, string Tag, double Bonus)[] GoodExtras =
        new (string Key, double Bonus)[]
        {
            ("hdr", 0.75), ("dv", 0.5), ("dolby.vision", 0.5), ("atmos", 0.5), ("x265", 0.5), ("hevc", 0.5),
        }
        .Select(e => (new Regex(@"(^|[.\s\-_])" + Regex.Escape(e.Key) + @"($|[.\s\-_])", RegexOptions.CultureInvariant), e.Key.ToUpperInvariant(), e.Bonus))
        .ToArray();

    [GeneratedRegex(@"\b(CAM|HDCAM|TS|TELESYNC|HDTS|TC|SCR|SCREENER|WORKPRINT)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bad();

    [GeneratedRegex(@"\b(2160p|4k|1080p|720p|576p|480p)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Res();

    /// <summary>Finds the resolution in a release name (4k counts as 2160p).</summary>
    /// <param name="name">Release name.</param>
    /// <returns>e.g. "1080p", or null.</returns>
    public static string? ResolutionOf(string name)
    {
        var m = Res().Match(name);
        if (!m.Success)
        {
            return null;
        }

        var r = m.Groups[1].Value.ToLowerInvariant();
        return r == "4k" ? "2160p" : r;
    }

    /// <summary>Scores, filters and sorts results.</summary>
    /// <param name="results">Raw results.</param>
    /// <param name="preferResolutions">Preferred resolutions, best first.</param>
    /// <param name="minSeeders">Results with fewer seeders are dropped.</param>
    /// <param name="limit">How many to keep.</param>
    /// <returns>Best first.</returns>
    public static List<Ranked> Rank(IEnumerable<Torrent> results, IReadOnlyList<string> preferResolutions, int minSeeders = 1, int limit = 25)
    {
        var prefs = preferResolutions.Select(p => p.ToLowerInvariant()).ToList();
        var ranked = new List<Ranked>();
        foreach (var t in results)
        {
            if (t.Seeders < minSeeders)
            {
                continue;
            }

            var name = t.Name.ToLowerInvariant();
            var tags = new List<string>();
            var score = Math.Log2(t.Seeders + 1) * 2; // seeders matter, with diminishing returns
            var res = ResolutionOf(t.Name);
            if (res is not null)
            {
                var idx = prefs.IndexOf(res);
                if (idx >= 0)
                {
                    score += (prefs.Count - idx) * 2;
                }

                tags.Add(res);
            }

            var dotted = name.Replace(' ', '.');
            foreach (var (key, bonus) in GoodSource)
            {
                if (dotted.Contains(key, StringComparison.Ordinal))
                {
                    score += bonus;
                    tags.Add(key.ToUpperInvariant());
                    break;
                }
            }

            foreach (var (pattern, tag, bonus) in GoodExtras)
            {
                if (pattern.IsMatch(name))
                {
                    score += bonus;
                    tags.Add(tag);
                }
            }

            if (t.Freeleech)
            {
                score += 3;
                tags.Insert(0, "FREELEECH");
            }

            string? warning = null;
            if (Bad().IsMatch(t.Name) || t.Category == "103")
            {
                score -= 15;
                warning = "Looks like a cam/telesync copy";
            }

            ranked.Add(new Ranked(t, Math.Round(score, 2), res, tags, warning));
        }

        return ranked
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Torrent.Seeders)
            .Take(Math.Max(1, limit))
            .ToList();
    }
}

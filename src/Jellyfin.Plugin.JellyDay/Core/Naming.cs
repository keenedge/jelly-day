using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.JellyDay.Core;

/// <summary>Turns a scene release name into a clean folder name for Jellyfin.</summary>
public static partial class Naming
{
    private const RegexOptions Opts = RegexOptions.CultureInvariant;

    [GeneratedRegex(@"[.\s_\-]+(S\d{1,2}(E\d{1,3})?|Season[.\s_]?\d+|\d{1,2}x\d{2}|Complete)\b", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex TvMark();

    [GeneratedRegex(@"[.\s_\-(\[]+((?:19|20)\d{2})(?=[.\s_\-)\]]|$)", Opts)]
    private static partial Regex Year();

    [GeneratedRegex(@"[.\s_\-(\[]+(2160p|1080p|720p|480p|4k|uhd|bluray|blu-ray|web-?dl|webrip|hdtv|remux|x26[45]|h\.?26[45]|hevc)\b.*$", Opts | RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Junk();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]", Opts)]
    private static partial Regex BadChars();

    [GeneratedRegex(@"[._]+", Opts)]
    private static partial Regex DotsUnderscores();

    [GeneratedRegex(@"\s+", Opts)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?:^|[.\s_\-(\[])S(\d{1,2})[.\s_]*-[.\s_]*S?(\d{1,2})(?![\dEe])", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonRange();

    [GeneratedRegex(@"(?:^|[.\s_\-(\[])S(\d{1,2})[.\s_]?E(\d{1,3})(?:(?:[.\s_]?-[.\s_]?E?|[.\s_]?E)(\d{1,3})(?![\dpi]))?(?!\d)", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"(?:^|[.\s_\-(\[])(\d{1,2})x(\d{2,3})(?!\d)", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex CrossEpisode();

    [GeneratedRegex(@"(?:^|[.\s_\-(\[])(?:S|Season[.\s_]?)(\d{1,2})(?![\dEe])", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonOnly();

    [GeneratedRegex(@"\bComplete\b", Opts | RegexOptions.IgnoreCase)]
    private static partial Regex CompleteWord();

    [GeneratedRegex(@"[^a-z0-9]+", Opts)]
    private static partial Regex NonAlnum();

    /// <summary>Reads season and episode numbers from a TV release name.</summary>
    /// <param name="release">Release name.</param>
    /// <returns>What the release covers.</returns>
    public static EpisodeInfo Episode(string release)
    {
        var range = SeasonRange().Match(release);
        if (range.Success)
        {
            var from = int.Parse(range.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var to = int.Parse(range.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (to > from)
            {
                return new EpisodeInfo(from, to, null, null, true);
            }
        }

        var se = SeasonEpisode().Match(release);
        if (se.Success)
        {
            var season = Num(se.Groups[1].Value);
            var ep = Num(se.Groups[2].Value);
            int? epEnd = se.Groups[3].Success && Num(se.Groups[3].Value) > ep ? Num(se.Groups[3].Value) : null;
            return new EpisodeInfo(season, null, ep, epEnd, false);
        }

        var x = CrossEpisode().Match(release);
        if (x.Success)
        {
            return new EpisodeInfo(Num(x.Groups[1].Value), null, Num(x.Groups[2].Value), null, false);
        }

        var s = SeasonOnly().Match(release);
        if (s.Success)
        {
            return new EpisodeInfo(Num(s.Groups[1].Value), null, null, null, false);
        }

        return new EpisodeInfo(null, null, null, null, CompleteWord().IsMatch(release));
    }

    /// <summary>A key that is the same for every release of one show or film ("Breaking.Bad.2008" and "Breaking Bad").</summary>
    /// <param name="title">Series or movie name.</param>
    /// <returns>Lower-case letters and digits, without a trailing year.</returns>
    public static string TitleKey(string title)
    {
        var y = Year().Match(title);
        var head = y.Success && y.Index > 0 ? title[..y.Index] : title;
        return NonAlnum().Replace(head.ToLowerInvariant(), string.Empty);
    }

    private static int Num(string s) => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>'The.Last.of.Us.S02E03.1080p.WEB-DL-GRP' -> 'The Last of Us'. A year right before SxxEyy is kept.</summary>
    /// <param name="release">Release name.</param>
    /// <returns>Series folder name.</returns>
    public static string SeriesName(string release)
    {
        var m = TvMark().Match(release);
        var head = m.Success ? release[..m.Index] : Junk().Replace(release, string.Empty);
        var y = Year().Match(head);
        if (y.Success && y.Index + y.Length >= head.TrimEnd('.', ')', ' ').Length - 1)
        {
            return $"{Tidy(head[..y.Index])} ({y.Groups[1].Value})";
        }

        return Tidy(head);
    }

    /// <summary>'Dune.Part.Two.2024.2160p.UHD.BluRay-GRP' -> 'Dune Part Two (2024)' (Jellyfin's preferred style).</summary>
    /// <param name="release">Release name.</param>
    /// <param name="withYear">Whether to append the year.</param>
    /// <returns>Movie folder name.</returns>
    public static string MovieName(string release, bool withYear = true)
    {
        Match? last = null;
        foreach (Match y in Year().Matches(release))
        {
            last = y; // last year-looking token wins ("2001.A.Space.Odyssey.1968")
        }

        if (last is not null && last.Index > 0)
        {
            var title = Tidy(release[..last.Index]);
            return withYear ? $"{title} ({last.Groups[1].Value})" : title;
        }

        return Tidy(Junk().Replace(release, string.Empty));
    }

    private static string Tidy(string raw)
    {
        var name = DotsUnderscores().Replace(raw, " ").Trim(' ', '-', '(', '[');
        name = BadChars().Replace(name, string.Empty);
        name = Spaces().Replace(name, " ").Trim();
        return name.Length == 0 ? "Unknown" : name;
    }
}

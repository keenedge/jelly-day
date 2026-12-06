using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Tor2Jelly.Core;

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

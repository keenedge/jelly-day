using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.JellyDay.Configuration;

/// <summary>
/// Everything an admin sets on the plugin's dashboard page. Jellyfin only lets administrators read or
/// change plugin configuration, so the cookie and password here never reach regular users.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // --- TorrentDay ---

    /// <summary>Gets or sets the TorrentDay mirror the cookie was copied from.</summary>
    public string TdBaseUrl { get; set; } = "https://www.torrentday.com/";

    /// <summary>Gets or sets the whole Cookie header from a logged-in browser.</summary>
    public string TdCookie { get; set; } = string.Empty;

    /// <summary>Gets or sets the browser User-Agent (needed when Cloudflare is in front).</summary>
    public string TdUserAgent { get; set; } =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    /// <summary>Gets or sets comma-separated category ids to search. Empty means all.</summary>
    public string TdCategories { get; set; } = string.Empty;

    // --- rtorrent on Whatbox ---

    /// <summary>Gets or sets the rtorrent XML-RPC URL, e.g. https://SERVER.whatbox.ca/xmlrpc.</summary>
    public string RtXmlRpcUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the Whatbox username.</summary>
    public string RtUsername { get; set; } = string.Empty;

    /// <summary>Gets or sets the Whatbox password.</summary>
    public string RtPassword { get; set; } = string.Empty;

    /// <summary>Gets or sets the ruTorrent label put on every torrent.</summary>
    public string RtLabel { get; set; } = "jelly-day";

    /// <summary>Gets or sets the folder movies go into (each gets "Name (Year)").</summary>
    public string RtDirMovies { get; set; } = "/home/thrag/files/Movies";

    /// <summary>Gets or sets the folder TV goes into (each series gets its own folder).</summary>
    public string RtDirTv { get; set; } = "/home/thrag/files/Shows";

    /// <summary>Gets or sets the folder for anything else. Empty means rtorrent's default.</summary>
    public string RtDirDefault { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether movie folders include the year.</summary>
    public bool MovieFolderYear { get; set; } = true;

    // --- Ranking ---

    /// <summary>Gets or sets the preferred resolutions, best first.</summary>
    public string PreferResolutions { get; set; } = "2160p,1080p,720p";

    /// <summary>Gets or sets the fewest seeders a result needs to be shown.</summary>
    public int MinSeeders { get; set; } = 1;

    /// <summary>Gets or sets how many unique listings to show (copies of the same title, quality, season and episode count once).</summary>
    public int MaxResults { get; set; } = 25;

    // --- Who can use it ---

    /// <summary>Gets or sets comma-separated Jellyfin usernames allowed to search and send. Empty means every signed-in user.</summary>
    public string AllowedUsers { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether to add the search button to Jellyfin's web interface.</summary>
    public bool InjectWebButton { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to add a "Torrents" section to Jellyfin's own search page. Off unless an admin turns it on.</summary>
    public bool ShowInJellyfinSearch { get; set; }

    /// <summary>Gets a value indicating whether the web interface needs the plugin's script at all.</summary>
    public bool NeedsWebScript => InjectWebButton || ShowInJellyfinSearch;

    /// <summary>Gets or sets a value indicating whether to show a small diagnostics panel in the web and TV app (for troubleshooting).</summary>
    public bool ShowDiagnostics { get; set; }
}

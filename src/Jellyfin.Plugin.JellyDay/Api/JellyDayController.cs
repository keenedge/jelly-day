using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net.Mime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyDay.Core;
using Jellyfin.Plugin.JellyDay.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyDay.Api;

/// <summary>
/// Search and send endpoints. Any signed-in Jellyfin user may call them (unless the admin limits who can);
/// the TorrentDay cookie and Whatbox password stay on the server and are never returned.
/// </summary>
[ApiController]
[Route("JellyDay")]
[Authorize]
[Produces(MediaTypeNames.Application.Json)]
public partial class JellyDayController : ControllerBase
{
    private readonly JellyDayService _service;
    private readonly MetadataLookup _metadata;
    private readonly ILogger<JellyDayController> _logger;

    /// <summary>Initializes a new instance of the <see cref="JellyDayController"/> class.</summary>
    /// <param name="service">The service.</param>
    /// <param name="metadata">Poster and description lookup.</param>
    /// <param name="logger">Logger.</param>
    public JellyDayController(JellyDayService service, MetadataLookup metadata, ILogger<JellyDayController> logger)
    {
        _service = service;
        _metadata = metadata;
        _logger = logger;
    }

    /// <summary>Tells the web interface whether to show the search button for this user.</summary>
    /// <returns>Status.</returns>
    [HttpGet("Status")]
    public ActionResult<StatusDto> GetStatus()
    {
        return new StatusDto(IsAllowed(), _service.CanSearch, _service.CanSend, IsAdmin(), _service.Config.InjectWebButton, _service.Config.ShowInJellyfinSearch, _service.Config.ShowDiagnostics, Plugin.Instance?.Version.ToString() ?? string.Empty);
    }

    /// <summary>Searches TorrentDay and ranks the results.</summary>
    /// <param name="q">Search text, or an IMDb id (tt0903747) for one title's torrents.</param>
    /// <param name="free">Freeleech only.</param>
    /// <param name="type">movies, tv, or empty for everything.</param>
    /// <param name="res">Only these resolutions, comma-separated (1080p,2160p), or empty for every quality.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Ranked results.</returns>
    [HttpGet("Search")]
    public async Task<ActionResult<SearchResultDto>> Search([FromQuery, Required] string q, [FromQuery] bool free = false, [FromQuery] string? type = null, [FromQuery] string? res = null, CancellationToken ct = default)
    {
        if (!IsAllowed())
        {
            return Problem403();
        }

        if (string.IsNullOrWhiteSpace(q))
        {
            return BadRequest(new ErrorDto("Type something to search for."));
        }

        try
        {
            var ranked = await _service.SearchAsync(q.Trim(), free, type, ct).ConfigureAwait(false);
            if (ImdbId().IsMatch(q.Trim()))
            {
                // An IMDb id asks for one title's torrents; drop anything TorrentDay matched loosely.
                ranked = ranked.Where(r => string.Equals(r.Torrent.Imdb, q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var total = ranked.Count;
            if (!string.IsNullOrWhiteSpace(res))
            {
                var wanted = res.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                ranked = ranked.Where(r => wanted.Contains(r.Resolution, StringComparer.OrdinalIgnoreCase)).ToList();
            }

            return new SearchResultDto(ResultOrder.Unique(ranked, _service.MaxResults).Select(ResultDto.From).ToList(), ranked.Count, total);
        }
        catch (TorrentDayException ex)
        {
            _logger.LogWarning("Jelly Day search failed: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway, new ErrorDto(ex.Message));
        }
    }

    /// <summary>Poster, title and description for the shows and films in a results list.</summary>
    /// <param name="ids">Comma-separated keys from the results' Group field, e.g. "tv:1396,movie:603".</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What was found, by key.</returns>
    [HttpGet("Meta")]
    public async Task<ActionResult<MetaDto>> Meta([FromQuery, Required] string ids, CancellationToken ct = default)
    {
        if (!IsAllowed())
        {
            return Problem403();
        }

        var found = await _metadata.LookupAsync(ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), ct).ConfigureAwait(false);
        return new MetaDto(found);
    }

    /// <summary>Downloads a result from a recent search and sends it to rtorrent.</summary>
    /// <param name="request">Which torrent.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Where it went.</returns>
    [HttpPost("Grab")]
    [Consumes(MediaTypeNames.Application.Json)]
    public async Task<ActionResult<GrabResultDto>> Grab([FromBody, Required] GrabRequestDto request, CancellationToken ct = default)
    {
        if (!IsAllowed())
        {
            return Problem403();
        }

        try
        {
            var (torrent, directory) = await _service.GrabAsync(request.Id, User.Identity?.Name ?? string.Empty, ct).ConfigureAwait(false);
            _logger.LogInformation("Jelly Day: {User} sent {Name} to rtorrent ({Directory})", User.Identity?.Name, torrent.Name, directory);
            return new GrabResultDto(torrent.Name, directory);
        }
        catch (KeyNotFoundException ex)
        {
            return BadRequest(new ErrorDto(ex.Message));
        }
        catch (Exception ex) when (ex is TorrentDayException or RTorrentException)
        {
            _logger.LogWarning("Jelly Day send failed: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway, new ErrorDto(ex.Message));
        }
    }

    /// <summary>Lists what Jelly Day has sent to rtorrent, with progress.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Downloads.</returns>
    [HttpGet("Downloads")]
    public async Task<ActionResult<DownloadsDto>> Downloads(CancellationToken ct = default)
    {
        if (!IsAllowed())
        {
            return Problem403();
        }

        try
        {
            var list = await _service.ListDownloadsAsync(ct).ConfigureAwait(false);
            return new DownloadsDto(list.Select(DownloadDto.From).ToList());
        }
        catch (RTorrentException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new ErrorDto(ex.Message));
        }
    }

    /// <summary>Checks the rtorrent connection. Admins only.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>rtorrent's version or the error.</returns>
    [HttpGet("Health")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult<HealthDto>> Health(CancellationToken ct = default)
    {
        try
        {
            return new HealthDto(await _service.PingRTorrentAsync(ct).ConfigureAwait(false), null);
        }
        catch (RTorrentException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new HealthDto(null, ex.Message));
        }
    }

    /// <summary>After the label setting changes, moves torrents from the old label to the new one. Admins only.</summary>
    /// <param name="request">The old label.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>How many torrents were moved, or the error.</returns>
    [HttpPost("Relabel")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult<RelabelResultDto>> Relabel([FromBody] RelabelRequest request, CancellationToken ct = default)
    {
        try
        {
            var moved = await _service.MoveToCurrentLabelAsync(request.From ?? string.Empty, ct).ConfigureAwait(false);
            _logger.LogInformation("Jelly Day moved {Count} torrents from label {From} to {To}", moved, request.From, _service.Config.RtLabel);
            return new RelabelResultDto(moved, null);
        }
        catch (RTorrentException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new RelabelResultDto(0, ex.Message));
        }
    }

    /// <summary>The script that adds the search button and screen to Jellyfin's web interface. Holds no secrets.</summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult ClientScript()
    {
        Response.Headers.CacheControl = Request.Query.ContainsKey("v") && Request.Query["v"] == WebAssets.ScriptVersion
            ? "public, max-age=31536000, immutable"
            : "no-cache";
        return Content(WebAssets.Script, "application/javascript; charset=utf-8");
    }

    /// <summary>A stand-alone search page, for when the button can't be added to the web interface.</summary>
    /// <returns>HTML.</returns>
    [HttpGet("Page")]
    [AllowAnonymous]
    [Produces(MediaTypeNames.Text.Html)]
    public ActionResult Page()
    {
        Response.Headers.CacheControl = "no-cache";
        return Content(WebAssets.Page, "text/html; charset=utf-8");
    }

    private bool IsAdmin() => User.IsInRole("Administrator");

    private bool IsAllowed()
    {
        if (IsAdmin())
        {
            return true;
        }

        var allowed = (_service.Config.AllowedUsers ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return allowed.Length == 0 || allowed.Contains(User.Identity?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);
    }

    private ObjectResult Problem403() =>
        StatusCode(StatusCodes.Status403Forbidden, new ErrorDto("Your Jellyfin account isn't allowed to use Jelly Day. Ask the server admin."));

    [GeneratedRegex(@"^tt\d{5,10}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImdbId();
}

/// <summary>Status for the web interface.</summary>
/// <param name="Allowed">Whether this user may search and send.</param>
/// <param name="CanSearch">Whether TorrentDay is configured.</param>
/// <param name="CanSend">Whether rtorrent is configured.</param>
/// <param name="IsAdmin">Whether this user is an admin.</param>
/// <param name="ShowButton">Whether the admin wants the button shown.</param>
/// <param name="ShowInSearch">Whether the admin wants a Torrents section on Jellyfin's search page.</param>
/// <param name="Diagnostics">Whether the admin turned on the on-screen diagnostics panel.</param>
/// <param name="Version">The installed plugin version.</param>
public record StatusDto(bool Allowed, bool CanSearch, bool CanSend, bool IsAdmin, bool ShowButton, bool ShowInSearch, bool Diagnostics, string Version);

/// <summary>Search results.</summary>
/// <param name="Results">Unique listings, grouped by show or film.</param>
/// <param name="Total">How many torrents matched the quality filter, counting every copy.</param>
/// <param name="AllQualities">How many torrents matched before the quality filter.</param>
public record SearchResultDto(IReadOnlyList<ResultDto> Results, int Total, int AllQualities);

/// <summary>One ranked result, as shown to users.</summary>
/// <param name="Id">Torrent id.</param>
/// <param name="Name">Release name.</param>
/// <param name="Category">Category label.</param>
/// <param name="Kind">movie, tv or other.</param>
/// <param name="Size">Bytes.</param>
/// <param name="Seeders">Seeders.</param>
/// <param name="Leechers">Leechers.</param>
/// <param name="Freeleech">Freeleech.</param>
/// <param name="Added">Upload time, unix seconds.</param>
/// <param name="Score">Ranking score.</param>
/// <param name="Tags">Badges.</param>
/// <param name="Warning">Cam/telesync warning.</param>
/// <param name="Title">Series or movie name, from the release name.</param>
/// <param name="Group">Show or film this belongs to; "tv:&lt;tmdb id&gt;" and "movie:&lt;tmdb id&gt;" can be passed to Meta.</param>
/// <param name="Pack">TV only: series, season or episode.</param>
/// <param name="Season">TV only: season (first season for a multi-season pack).</param>
/// <param name="SeasonEnd">TV only: last season of a multi-season pack.</param>
/// <param name="Episode">TV only: episode.</param>
/// <param name="EpisodeEnd">TV only: last episode of a multi-episode release.</param>
/// <param name="Copies">Other torrents of the same title, quality, season and episode, most seeders first.</param>
/// <param name="Imdb">IMDb id (tt...), if TorrentDay knows it; searching for it lists that title's torrents.</param>
public record ResultDto(
    int Id,
    string Name,
    string Category,
    string Kind,
    long Size,
    int Seeders,
    int Leechers,
    bool Freeleech,
    long Added,
    double Score,
    IReadOnlyList<string> Tags,
    string? Warning,
    string Title,
    string Group,
    string? Pack,
    int? Season,
    int? SeasonEnd,
    int? Episode,
    int? EpisodeEnd,
    IReadOnlyList<ResultDto> Copies,
    string? Imdb)
{
    /// <summary>Maps a ranked result.</summary>
    /// <param name="r">Ranked result.</param>
    /// <returns>The DTO.</returns>
    public static ResultDto From(Ranked r) => From(ResultOrder.Arrange([r])[0]);

    /// <summary>Maps an arranged result.</summary>
    /// <param name="p">Result with its grouping.</param>
    /// <returns>The DTO.</returns>
    public static ResultDto From(Placed p)
    {
        var r = p.Result;
        var e = p.Episode;
        return new(
            r.Torrent.Id, r.Torrent.Name, r.Torrent.CategoryLabel, r.Torrent.Kind, r.Torrent.Size, r.Torrent.Seeders, r.Torrent.Leechers,
            r.Torrent.Freeleech, r.Torrent.Added.ToUnixTimeSeconds(), r.Score, r.Tags, r.Warning,
            p.Title, p.Group, e?.Pack, e?.Season, e?.SeasonEnd, e?.Episode, e?.EpisodeEnd, p.Copies.Select(From).ToList(), r.Torrent.Imdb);
    }
}

/// <summary>Poster and description lookups.</summary>
/// <param name="Items">Found entries by key.</param>
public record MetaDto(IReadOnlyDictionary<string, MediaInfo> Items);

/// <summary>Downloads list.</summary>
/// <param name="Downloads">Unfinished first, newest first.</param>
public record DownloadsDto(IReadOnlyList<DownloadDto> Downloads);

/// <summary>One download, as shown to users.</summary>
/// <param name="Name">Torrent name.</param>
/// <param name="Status">Downloading, Waiting for peers, Paused, Stopped, Checking, Seeding or Done.</param>
/// <param name="Progress">0 to 1.</param>
/// <param name="Size">Total bytes.</param>
/// <param name="Completed">Bytes done.</param>
/// <param name="DownRate">Bytes/s.</param>
/// <param name="UpRate">Bytes/s.</param>
/// <param name="Eta">Seconds left at the current speed, or null.</param>
/// <param name="RequestedBy">Who sent it.</param>
/// <param name="Message">rtorrent's message, if any.</param>
/// <param name="Folder">Folder name (last part of the path).</param>
/// <param name="StartedAt">Unix seconds, 0 if unknown.</param>
public record DownloadDto(string Name, string Status, double Progress, long Size, long Completed, long DownRate, long UpRate, long? Eta, string RequestedBy, string Message, string Folder, long StartedAt)
{
    /// <summary>Maps a download.</summary>
    /// <param name="d">Download.</param>
    /// <returns>The DTO.</returns>
    public static DownloadDto From(Download d) => new(
        d.Name,
        d.Status,
        d.Size > 0 ? Math.Round((double)d.Completed / d.Size, 4) : 0,
        d.Size,
        d.Completed,
        d.DownRate,
        d.UpRate,
        !d.Complete && d.DownRate > 0 ? (d.Size - d.Completed) / d.DownRate : null,
        d.RequestedBy,
        d.Message,
        d.Directory.TrimEnd('/').Split('/').LastOrDefault() ?? string.Empty,
        d.StartedAt);
}

/// <summary>Send request.</summary>
/// <param name="Id">Torrent id from a recent search.</param>
public record GrabRequestDto(int Id);

/// <summary>Send result.</summary>
/// <param name="Name">Release name.</param>
/// <param name="Directory">Folder on the seedbox.</param>
public record GrabResultDto(string Name, string Directory);

/// <summary>Relabel request.</summary>
/// <param name="From">The label the torrents have now.</param>
public record RelabelRequest(string? From);

/// <summary>Relabel result.</summary>
/// <param name="Moved">How many torrents were moved.</param>
/// <param name="Error">Error, if any.</param>
public record RelabelResultDto(int Moved, string? Error);

/// <summary>Health result.</summary>
/// <param name="RTorrent">rtorrent version.</param>
/// <param name="Error">Error, if any.</param>
public record HealthDto(string? RTorrent, string? Error);

/// <summary>An error message safe to show users.</summary>
/// <param name="Error">The message.</param>
public record ErrorDto(string Error);

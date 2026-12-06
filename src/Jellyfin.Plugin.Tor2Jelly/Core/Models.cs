using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Tor2Jelly.Core;

/// <summary>One TorrentDay search result.</summary>
/// <param name="Id">TorrentDay torrent id.</param>
/// <param name="Name">Release name.</param>
/// <param name="Category">Category id.</param>
/// <param name="CategoryLabel">Human category label.</param>
/// <param name="Kind">movie, tv or other: decides the download folder.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Seeders">Seeders.</param>
/// <param name="Leechers">Leechers.</param>
/// <param name="Completed">Times snatched.</param>
/// <param name="Files">File count.</param>
/// <param name="Added">When it was uploaded.</param>
/// <param name="Freeleech">Whether downloading it doesn't count against ratio.</param>
/// <param name="Imdb">IMDb id, if TorrentDay knows it.</param>
public sealed record Torrent(
    int Id,
    string Name,
    string Category,
    string CategoryLabel,
    string Kind,
    long Size,
    int Seeders,
    int Leechers,
    int Completed,
    int Files,
    DateTimeOffset Added,
    bool Freeleech,
    string? Imdb);

/// <summary>A torrent with its ranking score.</summary>
/// <param name="Torrent">The torrent.</param>
/// <param name="Score">Higher is better.</param>
/// <param name="Resolution">Detected resolution, if any.</param>
/// <param name="Tags">Badges to show (FREELEECH, 2160p, REMUX, HDR, ...).</param>
/// <param name="Warning">Set for cam/telesync copies.</param>
public sealed record Ranked(Torrent Torrent, double Score, string? Resolution, IReadOnlyList<string> Tags, string? Warning);

/// <summary>Raised when TorrentDay can't be searched or downloaded from.</summary>
public class TorrentDayException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="TorrentDayException"/> class.</summary>
    /// <param name="message">What went wrong, safe to show users.</param>
    /// <param name="inner">The underlying error.</param>
    public TorrentDayException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Raised when rtorrent can't be reached or rejects a torrent.</summary>
public class RTorrentException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="RTorrentException"/> class.</summary>
    /// <param name="message">What went wrong, safe to show users.</param>
    /// <param name="inner">The underlying error.</param>
    public RTorrentException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

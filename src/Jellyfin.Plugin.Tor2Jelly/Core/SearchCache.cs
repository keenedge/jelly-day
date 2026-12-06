using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Tor2Jelly.Core;

/// <summary>
/// Remembers recent search results so a send request only needs the torrent id. The name and kind that
/// decide the download folder come from TorrentDay, never from the browser.
/// </summary>
public class SearchCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);
    private readonly ConcurrentDictionary<int, (Torrent Torrent, DateTimeOffset Seen)> _items = new();

    /// <summary>Stores results.</summary>
    /// <param name="torrents">Results to remember.</param>
    public void Remember(IEnumerable<Torrent> torrents)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var t in torrents)
        {
            _items[t.Id] = (t, now);
        }

        if (_items.Count > 5000)
        {
            foreach (var old in _items.Where(kv => now - kv.Value.Seen > Lifetime).Select(kv => kv.Key).ToList())
            {
                _items.TryRemove(old, out _);
            }
        }
    }

    /// <summary>Looks up a torrent from a recent search.</summary>
    /// <param name="id">Torrent id.</param>
    /// <returns>The torrent, or null if it wasn't in a recent search.</returns>
    public Torrent? Find(int id)
    {
        return _items.TryGetValue(id, out var e) && DateTimeOffset.UtcNow - e.Seen <= Lifetime ? e.Torrent : null;
    }
}

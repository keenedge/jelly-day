/*
 * JellyDay for jellyfin-web.
 *
 * Adds a search button to Jellyfin's top bar and a full-screen search screen that works with a mouse,
 * a keyboard or a TV remote (LG webOS loads this same web interface from the server).
 *
 * Written as plain ES5 with XMLHttpRequest on purpose: older LG TVs run an old Chromium.
 * Holds no secrets: it only calls /JellyDay/Search and /JellyDay/Grab with the user's own Jellyfin token.
 */
(function () {
    'use strict';

    if (window.__jellyDay) {
        return;
    }
    window.__jellyDay = true;

    var SCRIPT_BUILD = '1.1.3';
    var statusAt = 0;
    var KEY = { LEFT: 37, UP: 38, RIGHT: 39, DOWN: 40, ENTER: 13, ESC: 27, BACKSPACE: 8, WEBOS_BACK: 461, TIZEN_BACK: 10009, BROWSER_BACK: 166 };
    var ICON = '<svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true" focusable="false"><path fill="currentColor" d="M5 20h14v-2H5v2zm7-3l6-6h-4V3h-4v8H6l6 6z"/></svg>';

    var root = findRoot();
    var standalone = !!window.JellyDayStandalone;
    var status = null;
    var statusToken = null;
    var overlay = null;
    var lastFocus = null;
    var noHeaderSince = 0;
    var state = { q: '', type: '', res: '1080p', free: false, results: [], armed: null, busy: false, view: 'search' };
    var dlTimer = null;
    var FILTER_ICON = '<svg width="16" height="16" viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M3 5h18l-7 8.5V20l-4-2v-4.5z"/></svg>';
    var SEARCH_HINT = 'Open a title, then press OK (or click) twice on a torrent to send it to the seedbox. Press Right for other copies (+N). Back closes this screen.';
    var DL_HINT = 'What has been sent to the seedbox, refreshed every few seconds. Back closes this screen.';

    // ---------- plumbing ----------

    function findRoot() {
        var scripts = document.getElementsByTagName('script');
        for (var i = scripts.length - 1; i >= 0; i--) {
            var src = scripts[i].src || '';
            var at = src.indexOf('JellyDay/ClientScript');
            if (at >= 0) {
                return src.substring(0, at);
            }
        }
        // Fall back to the folder above /web/.
        var path = window.location.pathname;
        var web = path.toLowerCase().lastIndexOf('/web/');
        return window.location.origin + (web >= 0 ? path.substring(0, web + 1) : '/');
    }

    function getToken() {
        try {
            if (window.ApiClient && typeof window.ApiClient.accessToken === 'function' && window.ApiClient.accessToken()) {
                return window.ApiClient.accessToken();
            }
        } catch (e) { /* ignore */ }
        try {
            var creds = JSON.parse(window.localStorage.getItem('jellyfin_credentials') || '{}');
            var servers = creds.Servers || [];
            var best = null;
            for (var i = 0; i < servers.length; i++) {
                if (servers[i].AccessToken && (!best || (servers[i].DateLastAccessed || 0) > (best.DateLastAccessed || 0))) {
                    best = servers[i];
                }
            }
            return best ? best.AccessToken : null;
        } catch (e2) {
            return null;
        }
    }

    // Jellyfin returns PascalCase JSON; turn keys into camelCase so either works.
    function camel(v) {
        var i;
        if (v instanceof Array) {
            for (i = 0; i < v.length; i++) { v[i] = camel(v[i]); }
            return v;
        }
        if (v && typeof v === 'object') {
            var out = {};
            for (var k in v) {
                if (Object.prototype.hasOwnProperty.call(v, k)) {
                    out[k.charAt(0).toLowerCase() + k.substring(1)] = camel(v[k]);
                }
            }
            return out;
        }
        return v;
    }

    function api(method, path, body, done) {
        var token = getToken();
        if (!token) {
            done('Sign in to Jellyfin first.', null, 401);
            return;
        }
        var xhr = new XMLHttpRequest();
        xhr.open(method, root + path, true);
        xhr.setRequestHeader('Authorization', 'MediaBrowser Token="' + token + '"');
        xhr.setRequestHeader('Accept', 'application/json');
        if (body) {
            xhr.setRequestHeader('Content-Type', 'application/json');
        }
        xhr.timeout = 120000;
        xhr.onreadystatechange = function () {
            if (xhr.readyState !== 4) {
                return;
            }
            var data = null;
            try { data = camel(JSON.parse(xhr.responseText)); } catch (e) { /* not JSON */ }
            if (xhr.status >= 200 && xhr.status < 300) {
                done(null, data, xhr.status);
            } else if (xhr.status === 401) {
                done('Your Jellyfin sign-in has expired. Sign in again.', data, xhr.status);
            } else {
                done((data && data.error) || (xhr.status ? 'Request failed (HTTP ' + xhr.status + ').' : 'No answer from the Jellyfin server.'), data, xhr.status);
            }
        };
        xhr.send(body ? JSON.stringify(body) : null);
    }

    // 1080p and 2160p switch on and off independently; with neither on (or All pressed) there is no quality filter.
    function toggleRes(current, value) {
        if (!value) { return ''; }
        var order = ['1080p', '2160p'];
        var on = {};
        var parts = current ? current.split(',') : [];
        for (var i = 0; i < parts.length; i++) { on[parts[i]] = true; }
        on[value] = !on[value];
        var out = [];
        for (var j = 0; j < order.length; j++) {
            if (on[order[j]]) { out.push(order[j]); }
        }
        return out.join(',');
    }

    function resLabel(res) {
        return res.split(',').join(' or ');
    }

    function resParam(res) {
        return res ? '&res=' + encodeURIComponent(res) : '';
    }

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    // ---------- show / film grouping shared by both result lists ----------
    //
    // The server sends results already grouped by show or film (complete-series packs first, then seasons
    // newest first, episodes in order). Each group gets a header; Meta fills in its poster and description.

    var KIND_COLOR = { tv: '#29b6f6', movie: '#ffb300' };
    var meta = {};

    function kindColor(kind) {
        return KIND_COLOR[kind] || '#78909c';
    }

    function range(a, b) {
        return a == null ? '' : (b != null && b !== a ? a + '–' + b : String(a));
    }

    // "Complete series", "Season 5", "Seasons 1–5", or "" when the release names no season.
    function seasonLabel(r) {
        if (r.pack === 'series') {
            return r.season != null ? 'Complete series (seasons ' + range(r.season, r.seasonEnd) + ')' : 'Complete series';
        }
        if (r.season == null) { return ''; }
        return (r.seasonEnd != null && r.seasonEnd !== r.season ? 'Seasons ' : 'Season ') + range(r.season, r.seasonEnd);
    }

    function seasonKey(r) {
        return r.pack === 'series' ? 'series' : r.season == null ? 'none' : r.season + '-' + (r.seasonEnd == null ? '' : r.seasonEnd);
    }

    // Season and episode as separate fields, for TV rows.
    function episodeFields(r, cls) {
        if (r.kind !== 'tv' || !r.pack) { return ''; }
        var season = r.pack === 'series' ? (r.season != null ? range(r.season, r.seasonEnd) : 'All') : range(r.season, r.seasonEnd) || '–';
        var episode = r.pack === 'episode' ? range(r.episode, r.episodeEnd) : 'All';
        return '<div class="' + cls + '-eps">' +
            '<span class="' + cls + '-fld"><span>Season</span>' + esc(season) + '</span>' +
            '<span class="' + cls + '-fld"><span>Episode</span>' + esc(episode) + '</span></div>';
    }

    // A title card: a button that opens the title's torrents (in the data-gbody box after it).
    function groupHeader(r, cls, g, summary, isOpen) {
        var known = /^(tv|movie):\d+$/.test(r.group);
        return '<button type="button" class="' + (cls === 'jd' ? 'jd-f ' : '') + cls + '-group" data-gtoggle="' + g + '" data-gkey="' + esc(r.group) +
            '" aria-expanded="' + (isOpen ? 'true' : 'false') + '" data-group="' + esc(known ? r.group : '') +
            '" style="border-left-color:' + kindColor(r.kind) + '">' +
            '<div class="' + cls + '-poster" style="display:none"></div>' +
            '<div class="' + cls + '-ginfo">' +
            '<div class="' + cls + '-kind" style="color:' + kindColor(r.kind) + '">' + (r.kind === 'tv' ? 'TV series' : r.kind === 'movie' ? 'Movie' : 'Other') + '</div>' +
            '<div class="' + cls + '-gtitle">' + esc(r.title || r.name) + '</div>' +
            '<div class="' + cls + '-overview"></div>' +
            '<div class="' + cls + '-gsum"><span class="' + cls + '-chev">' + (isOpen ? '▾' : '▸') + '</span> <span>' + esc(summary) + '</span></div>' +
            '</div></button>';
    }

    // "Seasons 2, 5 · 3 releases (+2 copies)" for a title's results: the seasons that are really there and
    // the rows the card opens to, with the extra copies under +N counted apart.
    function groupSummary(rows) {
        var copies = 0;
        var seen = {};
        var seasons = [];
        var series = false;
        for (var i = 0; i < rows.length; i++) {
            var r = rows[i];
            copies += (r.copies || []).length;
            if (r.pack === 'series' && r.season == null) { series = true; }
            if (r.season != null) {
                var end = r.seasonEnd != null ? r.seasonEnd : r.season;
                for (var n = r.season; n <= end && n - r.season < 50; n++) {
                    if (!seen[n]) { seen[n] = true; seasons.push(n); }
                }
            }
        }
        seasons.sort(function (a, b) { return a - b; });
        var parts = [];
        if (series) { parts.push('Complete series'); }
        if (seasons.length) { parts.push((seasons.length === 1 ? 'Season ' : 'Seasons ') + seasonList(seasons)); }
        parts.push(rows.length + (rows.length === 1 ? ' release' : ' releases') +
            (copies ? ' (+' + copies + (copies === 1 ? ' copy)' : ' copies)') : ''));
        return parts.join(' · ');
    }

    // [1,2,3,5] -> "1–3, 5"
    function seasonList(list) {
        var out = [];
        for (var i = 0; i < list.length; i++) {
            var j = i;
            while (j + 1 < list.length && list[j + 1] === list[j] + 1) { j++; }
            out.push(j > i ? list[i] + '–' + list[j] : String(list[i]));
            i = j;
        }
        return out.join(', ');
    }

    // Which title cards are open, by group key, in the Jelly Day screen (jd) and Jellyfin's search (jd-ss).
    var openKeys = { 'jd': {}, 'jd-ss': {} };
    // Titles whose full torrent list was already fetched by IMDb id, by group key and filters.
    var fullLoaded = {};

    function toggleGroup(btn, root) {
        var body = root.querySelector('[data-gbody="' + btn.getAttribute('data-gtoggle') + '"]');
        if (!body) { return false; }
        var open = !/(^| )jd-open( |$)/.test(body.className);
        (open ? addClass : removeClass)(body, 'jd-open');
        btn.setAttribute('aria-expanded', open ? 'true' : 'false');
        var chev = btn.querySelector('[class$="-chev"]');
        if (chev) { chev.textContent = open ? '▾' : '▸'; }
        openKeys[/jd-ss-group/.test(btn.className) ? 'jd-ss' : 'jd'][btn.getAttribute('data-gkey')] = open;
        return open;
    }

    // A word search only gets TorrentDay's first ~100 matches, so a title can be missing seasons. When its card
    // opens, search again by the title's IMDb id, which returns that title's torrents only, and put them in.
    // params: the filters of the original search (&type=...&res=...). done(newResults) redraws.
    function loadFullTitle(btn, results, params, done) {
        var key = btn.getAttribute('data-gkey');
        var first = null;
        var imdb = null;
        for (var i = 0; i < results.length; i++) {
            if (results[i].group === key) {
                if (!first) { first = results[i]; }
                if (!imdb && results[i].imdb) { imdb = results[i].imdb; }
            }
        }
        var cacheKey = key + '|' + params;
        if (!imdb || fullLoaded[cacheKey]) { return; }
        fullLoaded[cacheKey] = true;
        var sum = btn.querySelector('[class$="-gsum"] span:last-child');
        var before = sum ? sum.textContent : '';
        if (sum) { sum.textContent = before + ' · looking for more on TorrentDay…'; }
        api('GET', 'JellyDay/Search?q=' + encodeURIComponent(imdb) + params, null, function (err, data) {
            var found = (!err && data && data.results) || [];
            var rows = [];
            for (var j = 0; j < found.length; j++) {
                if (found[j].kind === first.kind) {
                    found[j].group = key;
                    found[j].title = first.title;
                    rows.push(found[j]);
                }
            }
            if (err || rows.length <= 0) {
                if (err) { delete fullLoaded[cacheKey]; }
                if (sum && sum.parentNode) { sum.textContent = before; }
                return;
            }
            var out = [];
            var placed = false;
            for (var k = 0; k < results.length; k++) {
                if (results[k].group !== key) {
                    out.push(results[k]);
                } else if (!placed) {
                    placed = true;
                    for (var m = 0; m < rows.length; m++) { out.push(rows[m]); }
                }
            }
            done(out, key);
        });
    }

    function searchParams(type, res, free) {
        return (free ? '&free=true' : '') + (type ? '&type=' + type : '') + resParam(res);
    }

    // How many titles (show or film groups) the results hold.
    function groupCount(results) {
        var n = 0;
        for (var i = 0; i < results.length; i++) {
            if (!i || results[i].group !== results[i - 1].group) { n++; }
        }
        return n;
    }

    function seasonHeader(r, cls) {
        var label = seasonLabel(r);
        return '<div class="' + cls + '-season" style="color:' + kindColor(r.kind) + '">' + esc(label || 'Other releases') + '</div>';
    }

    // Fills posters and descriptions into the group headers under el.
    function fillMeta(el) {
        var heads = el.querySelectorAll('[data-group]');
        var want = [];
        var seen = {};
        var i;
        for (i = 0; i < heads.length; i++) {
            var g = heads[i].getAttribute('data-group');
            if (g && !seen[g] && !meta.hasOwnProperty(g)) { seen[g] = true; want.push(g); }
        }
        function paint() {
            for (var j = 0; j < heads.length; j++) {
                var info = meta[heads[j].getAttribute('data-group')];
                if (!info) { continue; }
                var poster = heads[j].children[0];
                if (info.poster && !poster.firstChild) {
                    var img = document.createElement('img');
                    img.alt = '';
                    img.src = info.poster;
                    img.onload = showPoster(poster);
                    poster.appendChild(img);
                }
                var text = heads[j].children[1];
                if (info.title) {
                    text.children[1].textContent = info.title + (info.year ? ' (' + info.year + ')' : '');
                }
                if (info.overview) { text.children[2].textContent = info.overview; }
            }
        }
        function showPoster(box) {
            return function () { box.style.display = ''; };
        }
        paint();
        if (!want.length) { return; }
        for (i = 0; i < want.length; i++) { meta[want[i]] = null; } // asked for; don't ask again while waiting
        api('GET', 'JellyDay/Meta?ids=' + encodeURIComponent(want.join(',')), null, function (err, data) {
            var items = (!err && data && data.items) || {};
            for (var k = 0; k < want.length; k++) {
                if (items[want[k]]) {
                    meta[want[k]] = items[want[k]];
                } else if (err) {
                    delete meta[want[k]]; // try again next time
                }
            }
            if (el.parentNode || el === document.body) { paint(); }
        });
    }

    // The results with their show and season headers. In a season that has a full-season pack, the single
    // episodes go behind an "Episodes" button (data-eps), in a hidden box that the button opens.
    // One collapsed card per title (at most `limit` titles); each opens to its seasons, episodes and copies.
    function listHtml(results, limit, cls, item) {
        var html = '';
        var inBox = false;
        var groups = 0;
        var n = results.length;
        for (var i = 0; i < n; i++) {
            var r = results[i];
            var prev = results[i - 1];
            var newGroup = !prev || prev.group !== r.group;
            if (inBox && (newGroup || seasonKey(prev) !== seasonKey(r))) {
                html += '</div>';
                inBox = false;
            }
            if (newGroup) {
                if (groups >= limit) { n = i; break; }
                if (prev) { html += '</div>'; }
                var rows = [];
                for (var k = i; k < results.length && results[k].group === r.group; k++) { rows.push(results[k]); }
                var isOpen = !!openKeys[cls][r.group];
                html += groupHeader(r, cls, groups, groupSummary(rows), isOpen) + '<div class="' + cls + '-gbody' + (isOpen ? ' jd-open' : '') + '" data-gbody="' + groups + '">';
                groups++;
            }
            html += headersBefore(r, prev, cls);
            if (!inBox && r.kind === 'tv' && r.pack === 'episode' && prev && prev.group === r.group &&
                prev.pack === 'season' && seasonKey(prev) === seasonKey(r)) {
                var count = 0;
                for (var j = i; j < n && results[j].group === r.group && seasonKey(results[j]) === seasonKey(r); j++) { count++; }
                html += '<button type="button" class="' + (cls === 'jd' ? 'jd-f ' : '') + cls + '-epbtn" data-eps="' + i + '" aria-expanded="false">' + epsLabel(count, false) + '</button>' +
                    '<div class="' + cls + '-epbox" data-epbox="' + i + '">';
                inBox = true;
            }
            html += item(r, i);
        }
        html += (inBox ? '</div>' : '') + (n ? '</div>' : '');
        return html;
    }

    // The only title card, when a search found just one (it is then opened straight away).
    function singleCard(root) {
        var cards = root.querySelectorAll('[data-gtoggle]');
        return cards.length === 1 && cards[0].getAttribute('aria-expanded') !== 'true' ? cards[0] : null;
    }

    function epsLabel(count, open) {
        return (open ? 'Hide episodes' : 'Episodes') + ' (' + count + ')';
    }

    function toggleEpisodes(btn, root) {
        var box = root.querySelector('[data-epbox="' + btn.getAttribute('data-eps') + '"]');
        if (!box) { return; }
        var open = !/(^| )jd-open( |$)/.test(box.className);
        (open ? addClass : removeClass)(box, 'jd-open');
        btn.textContent = epsLabel(box.querySelectorAll('[data-i]:not([data-c]),[data-ss]:not([data-ssc])').length, open);
        btn.setAttribute('aria-expanded', open ? 'true' : 'false');
    }

    // HTML for the headers that go before result r, given the result before it.
    function headersBefore(r, prev, cls) {
        var html = '';
        if (!prev || prev.group !== r.group) {
            if (r.kind === 'tv' && r.pack) { html += seasonHeader(r, cls); }
        } else if (r.kind === 'tv' && seasonKey(prev) !== seasonKey(r)) {
            html += seasonHeader(r, cls);
        }
        return html;
    }

    function humanSize(n) {
        var units = ['B', 'KB', 'MB', 'GB', 'TB'];
        var size = n;
        for (var i = 0; i < units.length; i++) {
            if (size < 1024 || i === units.length - 1) {
                return i === 0 ? Math.round(size) + ' B' : size.toFixed(1) + ' ' + units[i];
            }
            size /= 1024;
        }
        return n + ' B';
    }

    function age(unix) {
        var s = Math.max(0, Date.now() / 1000 - unix);
        if (s < 3600) { return Math.max(1, Math.round(s / 60)) + 'm ago'; }
        if (s < 86400) { return Math.round(s / 3600) + 'h ago'; }
        if (s < 86400 * 60) { return Math.round(s / 86400) + 'd ago'; }
        return Math.round(s / (86400 * 30)) + 'mo ago';
    }

    function addClass(el, c) { if ((' ' + el.className + ' ').indexOf(' ' + c + ' ') < 0) { el.className += ' ' + c; } }
    function removeClass(el, c) { el.className = (' ' + el.className + ' ').replace(' ' + c + ' ', ' ').replace(/^\s+|\s+$/g, ''); }

    // ---------- styles ----------

    function addStyles() {
        if (document.getElementById('jd-style')) {
            return;
        }
        var css = [
            '#jd-overlay{position:fixed;left:0;top:0;right:0;bottom:0;z-index:99999;background:#101418;color:#eee;',
            'font-family:inherit;font-size:20px;display:-webkit-box;display:-webkit-flex;display:flex;-webkit-box-orient:vertical;-webkit-flex-direction:column;flex-direction:column;}',
            '#jd-overlay *{box-sizing:border-box;}',
            '.jd-top{padding:24px 3% 12px;display:-webkit-flex;display:flex;-webkit-flex-wrap:wrap;flex-wrap:wrap;-webkit-align-items:center;align-items:center;}',
            '.jd-top>*{margin:6px 10px 6px 0;}',
            '.jd-radios{display:-webkit-inline-flex;display:inline-flex;}',
            '.jd-radios>*{margin-right:6px;}',
            '.jd-title{font-size:28px;font-weight:600;margin-right:24px;color:#00a4dc;}',
            '#jd-q{-webkit-flex:1 1 320px;flex:1 1 320px;min-width:200px;font-size:24px;padding:12px 16px;border-radius:8px;border:3px solid #444;background:#1c2228;color:#fff;}',
            '.jd-btn2{font-size:20px;padding:12px 18px;border-radius:8px;border:3px solid #333;background:#262d34;color:#ddd;cursor:pointer;}',
            '.jd-btn2.jd-on{background:#00a4dc;border-color:#00a4dc;color:#fff;}',
            '.jd-f:focus{outline:none;border-color:#fff !important;box-shadow:0 0 0 3px #00a4dc;}',
            '.jd-msg{padding:4px 3% 8px;min-height:36px;color:#bbb;}',
            '.jd-msg.jd-err{color:#ff8a80;}',
            '.jd-list{-webkit-flex:1;flex:1;overflow-y:auto;padding:4px 3% 40px;}',
            '.jd-row{display:block;width:100%;text-align:left;margin:0 0 10px;padding:14px 18px;border-radius:10px;border:3px solid #232a31;',
            'background:#1a2026;color:#eee;font-size:20px;cursor:pointer;font-family:inherit;}',
            '.jd-row:focus{background:#22303b;}',
            '.jd-row{border-left-width:8px;}',
            '.jd-line{display:-webkit-flex;display:flex;-webkit-align-items:stretch;align-items:stretch;margin:0 0 10px;}',
            '.jd-line>.jd-row{-webkit-flex:1;flex:1;min-width:0;margin:0;}',
            '.jd-more{-webkit-flex:0 0 96px;flex:0 0 96px;margin-left:10px;border-radius:10px;border:3px solid #232a31;background:#1a2026;color:#ddd;cursor:pointer;font-family:inherit;text-align:center;}',
            '.jd-more b{display:block;font-size:24px;}',
            '.jd-more span{display:block;font-size:14px;color:#999;}',
            '.jd-more:focus{background:#22303b;}',
            '.jd-epbtn{display:block;margin:0 0 10px;padding:10px 18px;border-radius:10px;border:3px solid #232a31;background:#1a2026;color:#29b6f6;font-size:19px;font-weight:600;cursor:pointer;font-family:inherit;}',
            '.jd-epbtn:focus{background:#22303b;}',
            '.jd-epbox{display:none;margin-left:24px;}',
            '.jd-epbox.jd-open{display:block;}',
            '.jd-copies{display:none;margin:-4px 0 14px 40px;}',
            '.jd-copies.jd-open{display:block;}',
            '.jd-copy{padding:10px 16px;font-size:18px;}',
            '.jd-copy .jd-name{font-size:18px;}',
            '.jd-group{display:-webkit-flex;display:flex;width:100%;text-align:left;margin:0 0 12px;padding:14px;border-radius:10px;background:#151a1f;border:3px solid #232a31;border-left:8px solid #78909c;color:#eee;font-family:inherit;font-size:20px;cursor:pointer;}',
            '.jd-group:focus{background:#22303b;}',
            '.jd-gsum{margin-top:8px;color:#ddd;font-size:17px;font-weight:600;}',
            '.jd-gbody{display:none;margin:0 0 22px 24px;}',
            '.jd-gbody.jd-open{display:block;}',
            '.jd-poster{-webkit-flex:0 0 140px;flex:0 0 140px;width:140px;height:210px;border-radius:6px;overflow:hidden;margin-right:20px;}',
            '.jd-poster img{display:block;width:100%;height:100%;object-fit:cover;}',
            '.jd-ginfo{-webkit-flex:1;flex:1;min-width:0;}',
            '.jd-kind{font-size:15px;font-weight:700;text-transform:uppercase;letter-spacing:1px;}',
            '.jd-gtitle{font-size:28px;font-weight:600;margin:4px 0 8px;}',
            '.jd-overview:empty,.jd-ss-overview:empty{display:none;}',
            '.jd-overview{color:#bbb;font-size:18px;line-height:1.4;display:-webkit-box;-webkit-line-clamp:5;-webkit-box-orient:vertical;overflow:hidden;}',
            '.jd-season{font-size:19px;font-weight:700;margin:14px 0 8px 4px;}',
            '.jd-eps{float:right;margin:0 0 6px 16px;}',
            '.jd-fld{display:inline-block;margin-left:10px;padding:4px 12px;border-radius:6px;background:#262f38;text-align:center;font-size:22px;font-weight:700;min-width:70px;}',
            '.jd-fld>span{display:block;font-size:12px;font-weight:600;color:#999;text-transform:uppercase;letter-spacing:1px;}',
            '.jd-name{font-size:21px;font-weight:600;word-break:break-all;}',
            '.jd-meta{margin-top:6px;color:#aaa;font-size:17px;}',
            '.jd-tag{display:inline-block;margin:6px 6px 0 0;padding:2px 8px;border-radius:4px;background:#333c45;color:#ddd;font-size:15px;}',
            '.jd-tag.jd-fl{background:#2e7d32;color:#fff;}',
            '.jd-warn{margin-top:6px;color:#ffb74d;font-size:17px;}',
            '.jd-act{display:none;margin-top:10px;font-size:19px;font-weight:600;color:#00a4dc;}',
            '.jd-armed .jd-act,.jd-sent .jd-act,.jd-failed .jd-act,.jd-sending .jd-act{display:block;}',
            '.jd-armed{border-color:#00a4dc;}',
            '.jd-sent .jd-act{color:#81c784;}',
            '.jd-failed .jd-act{color:#ff8a80;}',
            '.jd-hint{padding:0 3% 10px;color:#777;font-size:15px;}',
            '.jd-bar{height:10px;margin-top:10px;border-radius:5px;background:#333c45;overflow:hidden;}',
            '.jd-bar>div{height:100%;background:#00a4dc;}',
            '.jd-bar>div.jd-done{background:#2e7d32;}',
            '.jd-headerbtn svg{display:block;}',
            '.jd-modern{background:none;border:0;color:inherit;padding:12px;margin:0 2px;border-radius:50%;cursor:pointer;display:-webkit-inline-flex;display:inline-flex;}',
            '.jd-modern:hover,.jd-modern:focus{background:rgba(255,255,255,.1);outline:none;}',
            '.jd-fab{position:fixed;right:20px;bottom:20px;z-index:9999;width:56px;height:56px;border-radius:50%;border:0;background:#00a4dc;color:#fff;cursor:pointer;',
            'display:-webkit-flex;display:flex;-webkit-align-items:center;align-items:center;-webkit-justify-content:center;justify-content:center;}',
            '.jd-filters{display:-webkit-flex;display:flex;-webkit-flex-wrap:wrap;flex-wrap:wrap;-webkit-align-items:center;align-items:center;}',
            '.jd-top>.jd-filters{margin:0;}',
            '.jd-filters>*{margin:6px 10px 6px 0;}',
            '.jd-filterbtn,.jd-xbtn,.jd-backdrop,.jd-sheethead,.jd-flabel,.jd-done{display:none;}',
            // Phones: only the search box and the results. The filters (and Downloads) move into a sheet that slides
            // up from the bottom when Filters is tapped; a dot on the button counts filters changed from the defaults.
            '@media (max-width:760px){',
            '#jd-overlay{font-size:15px;}',
            '.jd-top{padding:8px 8px 4px;-webkit-flex-wrap:nowrap;flex-wrap:nowrap;}',
            '.jd-top>*{margin:0 6px 0 0;}',
            '.jd-title,.jd-searchbtn,.jd-hint,.jd-closebtn{display:none;}',
            '#jd-q{-webkit-flex:1 1 auto;flex:1 1 auto;min-width:0;font-size:16px;padding:9px 12px;border-width:2px;border-radius:20px;}',
            '.jd-filterbtn{display:-webkit-inline-flex;display:inline-flex;-webkit-align-items:center;align-items:center;position:relative;font-size:14px;padding:8px 10px;border-width:2px;border-radius:20px;white-space:nowrap;}',
            '.jd-filterbtn svg{margin-right:4px;}',
            '.jd-badge{display:none;position:absolute;top:-4px;right:-4px;min-width:18px;height:18px;border-radius:9px;background:#00a4dc;color:#fff;font-size:11px;line-height:18px;text-align:center;}',
            '.jd-filterbtn.jd-has .jd-badge{display:block;}',
            '.jd-xbtn{display:block;font-size:16px;padding:8px 11px;border-width:2px;border-radius:20px;margin-right:0;}',
            '.jd-filters{display:none;position:fixed;left:0;right:0;bottom:0;z-index:100001;margin:0;padding:6px 16px 16px;',
            'padding-bottom:calc(16px + env(safe-area-inset-bottom));background:#1a2026;border-radius:16px 16px 0 0;box-shadow:0 -6px 24px rgba(0,0,0,.5);max-height:85vh;overflow-y:auto;}',
            '#jd-overlay.jd-sheet .jd-filters{display:-webkit-flex;display:flex;}',
            '#jd-overlay.jd-sheet .jd-backdrop{display:block;position:fixed;left:0;top:0;right:0;bottom:0;z-index:100000;background:rgba(0,0,0,.55);margin:0;}',
            '.jd-sheethead{display:block;-webkit-flex:1 1 100%;flex:1 1 100%;text-align:center;font-weight:600;font-size:16px;padding:6px 0 4px;}',
            '.jd-sheethead:before{content:"";display:block;width:40px;height:4px;border-radius:2px;background:#555;margin:0 auto 10px;}',
            '.jd-flabel{display:block;-webkit-flex:1 1 100%;flex:1 1 100%;font-size:12px;font-weight:700;letter-spacing:1px;text-transform:uppercase;color:#999;margin:12px 0 4px;}',
            '.jd-filters>*{margin:4px 8px 4px 0;}',
            '.jd-filters .jd-btn2{font-size:16px;padding:10px 16px;border-width:2px;border-radius:20px;}',
            '.jd-radios{display:-webkit-flex;display:flex;margin:0;}',
            '.jd-radios>*{margin:4px 8px 4px 0;}',
            '.jd-done{display:block;-webkit-flex:1 1 100%;flex:1 1 100%;margin:16px 0 0 !important;background:#00a4dc !important;border-color:#00a4dc !important;color:#fff !important;font-weight:600;}',
            '.jd-msg{padding:2px 12px 6px;min-height:0;font-size:13px;}',
            '.jd-list{padding:2px 8px 30px;}',
            '.jd-group{padding:8px;margin-bottom:8px;border-width:2px;border-left-width:5px;font-size:15px;}',
            '.jd-poster{-webkit-flex:0 0 60px;flex:0 0 60px;width:60px;height:90px;margin-right:10px;}',
            '.jd-kind{font-size:11px;}',
            '.jd-gtitle{font-size:18px;margin:2px 0 4px;}',
            '.jd-overview{font-size:13px;-webkit-line-clamp:3;}',
            '.jd-gsum{font-size:13px;margin-top:4px;}',
            '.jd-gbody{margin:0 0 12px 6px;}',
            '.jd-season{font-size:14px;margin:8px 0 6px 2px;}',
            '.jd-row{padding:8px 10px;font-size:14px;border-width:2px;border-left-width:5px;}',
            '.jd-name{font-size:14px;}',
            '.jd-meta{font-size:12px;margin-top:3px;}',
            '.jd-tag{font-size:11px;margin:4px 4px 0 0;padding:1px 5px;}',
            '.jd-warn{font-size:12px;}',
            '.jd-act{font-size:14px;margin-top:6px;}',
            '.jd-eps{margin:0 0 4px 8px;}',
            '.jd-fld{font-size:15px;min-width:44px;padding:2px 6px;margin-left:4px;}',
            '.jd-fld>span{font-size:9px;}',
            '.jd-line{margin-bottom:6px;}',
            '.jd-more{-webkit-flex:0 0 52px;flex:0 0 52px;margin-left:6px;border-width:2px;}',
            '.jd-more b{font-size:16px;}',
            '.jd-more span{font-size:10px;}',
            '.jd-copies{margin:-2px 0 10px 14px;}',
            '.jd-copy{padding:6px 10px;font-size:13px;}',
            '.jd-copy .jd-name{font-size:13px;}',
            '.jd-epbtn{font-size:14px;padding:6px 12px;border-width:2px;margin-bottom:6px;}',
            '.jd-epbox{margin-left:10px;}',
            '.jd-fab{right:14px;bottom:14px;width:48px;height:48px;}',
            '}'
        ].join('');
        var style = document.createElement('style');
        style.id = 'jd-style';
        style.appendChild(document.createTextNode(css));
        (document.head || document.documentElement).appendChild(style);
    }

    // ---------- the button ----------

    function visible(el) {
        return !!el && el.offsetWidth > 0 && el.offsetHeight > 0;
    }

    // Where to put the button: the classic/TV header (.headerRight) or, in the newer "modern" layout,
    // the row of icon buttons on the right of the top bar.
    function headerTarget() {
        var classic = document.querySelectorAll('.headerRight');
        for (var i = 0; i < classic.length; i++) {
            if (visible(classic[i])) {
                var userBtn0 = classic[i].querySelector('.headerUserButton');
                return { el: classic[i], before: userBtn0 && userBtn0.parentNode === classic[i] ? userBtn0 : null, modern: false };
            }
        }
        // Modern layout: always right before the user's avatar button, so it sits in the same place for
        // every user and page. Matched by the avatar, not the label, so it works in every language.
        var bars = document.querySelectorAll('header.MuiAppBar-root, .MuiAppBar-root');
        for (var j = 0; j < bars.length; j++) {
            if (!visible(bars[j])) { continue; }
            var avatar = bars[j].querySelector('.MuiAvatar-root');
            var userBtn = avatar && avatar.closest ? avatar.closest('button, a') : null;
            if (!userBtn) {
                var labelled = bars[j].querySelector('button[aria-label="User Menu"]');
                userBtn = labelled || null;
            }
            if (userBtn && userBtn.parentNode) {
                return { el: userBtn.parentNode, before: userBtn, modern: true };
            }
        }
        return null;
    }

    function ensureButton() {
        if (standalone || !status || !status.allowed || !status.showButton) {
            return;
        }
        var existing = document.querySelector('.jd-headerbtn');
        var target = headerTarget();
        if (existing && visible(existing) && (!target || !target.before || existing.nextSibling === target.before)) {
            return;
        }
        if (target) {
            noHeaderSince = 0;
        } else if (!noHeaderSince) {
            noHeaderSince = Date.now();
        }
        // Only fall back to a floating button if no header has shown up for a while (pages still loading).
        if (!target && !existing && Date.now() - noHeaderSince < 8000) {
            return;
        }
        if (existing && target) {
            existing.parentNode.removeChild(existing); // the layout or header changed; move it next to the avatar
        } else if (existing || (!target && document.querySelector('.jd-fab'))) {
            return;
        }
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.title = 'Jelly Day: search TorrentDay';
        btn.setAttribute('aria-label', 'Jelly Day: search TorrentDay');
        btn.innerHTML = ICON;
        btn.onclick = function (e) {
            e.preventDefault();
            open();
        };
        if (target) {
            if (target.modern) {
                btn.className = 'jd-headerbtn jd-modern';
                btn.tabIndex = 0;
            } else {
                // Same markup as Jellyfin's own header buttons (font icon, not our svg), so it is the same
                // size and lines up with them. The TV's arrow-key navigation skipped the smaller, offset svg.
                btn.setAttribute('is', 'paper-icon-button-light');
                btn.className = 'jd-headerbtn headerButton headerButtonRight paper-icon-button-light';
                btn.innerHTML = '<span class="material-icons file_download" aria-hidden="true"></span>';
            }
            target.el.insertBefore(btn, target.before || target.el.firstChild);
            var fab = document.querySelector('.jd-fab');
            if (fab) { fab.parentNode.removeChild(fab); }
        } else if (document.body) {
            btn.className = 'jd-fab';
            document.body.appendChild(btn);
        }
    }

    function refreshStatus() {
        var token = getToken();
        if (!token) {
            status = null;
            statusToken = null;
            removeButtons();
            return;
        }
        // Re-check now and then so admin setting changes reach TVs that never reload the page.
        if (token === statusToken && Date.now() - statusAt < 60000) {
            return;
        }
        var recheck = token === statusToken;
        statusToken = token;
        statusAt = Date.now();
        api('GET', 'JellyDay/Status', null, function (err, data) {
            if (err && recheck) {
                return; // keep what we had; a blip shouldn't remove the button
            }
            status = err ? null : data;
            if (!status || !status.allowed || !status.showButton) {
                removeButtons();
            }
            ensureButton();
        });
    }

    function removeButtons() {
        var old = document.querySelectorAll('.jd-headerbtn, .jd-fab');
        for (var i = 0; i < old.length; i++) {
            old[i].parentNode.removeChild(old[i]);
        }
    }

    // ---------- the search screen ----------

    function open() {
        if (overlay) {
            return;
        }
        addStyles();
        lastFocus = document.activeElement;
        overlay = document.createElement('div');
        overlay.id = 'jd-overlay';
        overlay.setAttribute('role', 'dialog');
        overlay.setAttribute('aria-label', 'Jelly Day');
        overlay.innerHTML =
            '<div class="jd-top">' +
            '<div class="jd-title">Jelly Day</div>' +
            '<input id="jd-q" class="jd-f" type="search" placeholder="Search TorrentDay" autocomplete="off" />' +
            '<button type="button" class="jd-f jd-btn2 jd-searchbtn" data-act="search">Search</button>' +
            '<button type="button" class="jd-f jd-btn2 jd-filterbtn" data-act="filters" aria-haspopup="dialog">' + FILTER_ICON + '<span>Filters</span><b class="jd-badge"></b></button>' +
            '<button type="button" class="jd-f jd-btn2 jd-xbtn" data-act="close" aria-label="Close">✕</button>' +
            '<div class="jd-backdrop"></div>' +
            '<div class="jd-filters" role="group" aria-label="Filters">' +
            '<div class="jd-sheethead">Filters</div>' +
            '<span class="jd-flabel">Show</span>' +
            '<button type="button" class="jd-f jd-btn2" data-type="">All</button>' +
            '<button type="button" class="jd-f jd-btn2" data-type="movies">Movies</button>' +
            '<button type="button" class="jd-f jd-btn2" data-type="tv">TV</button>' +
            '<span class="jd-flabel">Quality</span>' +
            '<span class="jd-radios" role="group" aria-label="Quality">' +
            '<button type="button" class="jd-f jd-btn2" data-res="1080p">1080p</button>' +
            '<button type="button" class="jd-f jd-btn2" data-res="2160p">2160p</button>' +
            '<button type="button" class="jd-f jd-btn2" data-res="">All qualities</button>' +
            '</span>' +
            '<span class="jd-flabel">More</span>' +
            '<button type="button" class="jd-f jd-btn2" data-act="free">Freeleech only</button>' +
            '<button type="button" class="jd-f jd-btn2" data-act="downloads">Downloads</button>' +
            '<button type="button" class="jd-f jd-btn2 jd-closebtn" data-act="close">Close</button>' +
            '<button type="button" class="jd-f jd-btn2 jd-done" data-act="sheetdone">Show results</button>' +
            '</div></div>' +
            '<div class="jd-msg" aria-live="polite"></div>' +
            '<div class="jd-hint"></div>' +
            '<div class="jd-list"></div>';
        document.body.appendChild(overlay);
        overlay.addEventListener('click', onClick, false);
        q().value = state.q;
        if (state.view === 'downloads') {
            showDownloads();
            focusEl(overlay.querySelector('[data-act="downloads"]'));
            return;
        }
        syncToggles();
        renderResults();
        if (status && !status.canSearch) {
            message('An admin needs to add the TorrentDay cookie on the Jelly Day settings page first.', true);
        }
        focusEl(state.results.length ? overlay.querySelector('.jd-group, .jd-row') : q());
    }

    function close() {
        if (!overlay) {
            return;
        }
        overlay.parentNode.removeChild(overlay);
        overlay = null;
        stopTimer();
        state.armed = null;
        if (standalone) {
            window.location.href = root + 'web/';
            return;
        }
        if (lastFocus && lastFocus.focus) {
            try { lastFocus.focus(); } catch (e) { /* ignore */ }
        }
    }

    function q() { return overlay.querySelector('#jd-q'); }

    function message(text, isError) {
        var el = overlay && overlay.querySelector('.jd-msg');
        if (!el) { return; }
        el.textContent = text || '';
        el.className = 'jd-msg' + (isError ? ' jd-err' : '');
    }

    function syncToggles() {
        var types = overlay.querySelectorAll('[data-type]');
        for (var i = 0; i < types.length; i++) {
            (types[i].getAttribute('data-type') === state.type ? addClass : removeClass)(types[i], 'jd-on');
        }
        var res = overlay.querySelectorAll('[data-res]');
        for (var j = 0; j < res.length; j++) {
            var v = res[j].getAttribute('data-res');
            var on = v ? (',' + state.res + ',').indexOf(',' + v + ',') >= 0 : !state.res;
            (on ? addClass : removeClass)(res[j], 'jd-on');
            res[j].setAttribute('aria-pressed', on ? 'true' : 'false');
        }
        var dl = overlay.querySelector('[data-act="downloads"]');
        (state.view === 'downloads' ? addClass : removeClass)(dl, 'jd-on');
        overlay.querySelector('.jd-hint').textContent = state.view === 'downloads' ? DL_HINT : SEARCH_HINT;
        var free = overlay.querySelector('[data-act="free"]');
        (state.free ? addClass : removeClass)(free, 'jd-on');
        free.setAttribute('aria-pressed', state.free ? 'true' : 'false');
        var changed = (state.type ? 1 : 0) + (state.res !== '1080p' ? 1 : 0) + (state.free ? 1 : 0);
        var fb = overlay.querySelector('.jd-filterbtn');
        (changed ? addClass : removeClass)(fb, 'jd-has');
        fb.querySelector('.jd-badge').textContent = changed ? String(changed) : '';
    }

    // ---------- phone filter sheet ----------

    function sheetOpen() {
        return !!overlay && /(^| )jd-sheet( |$)/.test(overlay.className);
    }

    function openSheet() {
        state.sheetDirty = false;
        addClass(overlay, 'jd-sheet');
        focusEl(overlay.querySelector('.jd-filters .jd-on') || overlay.querySelector('.jd-filters .jd-btn2'));
    }

    // Closes the sheet; the search runs again if a filter changed while it was open.
    function closeSheet(rerun) {
        removeClass(overlay, 'jd-sheet');
        try { overlay.querySelector('.jd-filterbtn').focus(); } catch (e) { /* ignore */ }
        if (rerun && state.sheetDirty) {
            state.sheetDirty = false;
            backToSearch();
        }
    }

    function search() {
        state.q = q().value.replace(/^\s+|\s+$/g, '');
        if (!state.q) {
            message('Type something to search for.', true);
            focusEl(q());
            return;
        }
        if (state.busy) {
            return;
        }
        state.busy = true;
        state.armed = null;
        state.view = 'search';
        stopTimer();
        syncToggles();
        message('Searching for “' + state.q + '”…');
        openKeys.jd = {};
        var url = 'JellyDay/Search?q=' + encodeURIComponent(state.q) + searchParams(state.type, state.res, state.free);
        api('GET', url, null, function (err, data) {
            state.busy = false;
            if (!overlay) { return; }
            if (err) {
                message(err, true);
                return;
            }
            state.results = (data && data.results) || [];
            var total = (data && data.total) || state.results.length;
            var other = ((data && data.allQualities) || 0) - total;
            message(!state.results.length ? (other > 0 ? 'No ' + resLabel(state.res) + ' matches; ' + other + ' in other qualities. Pick “All qualities” to see them.' : 'No matches.') :
                groupCount(state.results) + (groupCount(state.results) === 1 ? ' title' : ' titles') + ', ' + total + ' torrents. Open a title to see its torrents.');
            renderResults();
            var first = overlay.querySelector('.jd-group, .jd-row');
            if (first) { focusEl(first); }
        });
    }

    function renderResults(keepPlace) {
        var list = overlay.querySelector('.jd-list');
        var scroll = list.scrollTop;
        state.armed = null;
        var html = listHtml(state.results, state.results.length, 'jd', function (r, i) {
            var n = (r.copies || []).length;
            return '<div class="jd-item"><div class="jd-line">' + resultRow(r, 'data-i="' + i + '"', false) +
                (n ? '<button type="button" class="jd-f jd-more" data-more="' + i + '" aria-expanded="false">' + moreLabel(n, false) + '</button>' : '') +
                '</div>' + (n ? '<div class="jd-copies" data-copies="' + i + '"></div>' : '') + '</div>';
        });
        list.innerHTML = html;
        list.scrollTop = keepPlace ? scroll : 0;
        fillMeta(list);
        var only = keepPlace ? null : singleCard(list);
        if (only) { activate(only); }
    }

    function resultRow(r, attrs, isCopy) {
        var tags = '';
        for (var t = 0; t < (r.tags || []).length; t++) {
            tags += '<span class="jd-tag' + (r.tags[t] === 'FREELEECH' ? ' jd-fl' : '') + '">' + esc(r.tags[t]) + '</span>';
        }
        return '<button type="button" class="jd-f jd-row' + (isCopy ? ' jd-copy' : '') + '" ' + attrs + ' style="border-left-color:' + kindColor(r.kind) + '">' +
            (isCopy ? '' : episodeFields(r, 'jd')) +
            '<div class="jd-name">' + esc(r.name) + '</div>' +
            '<div class="jd-meta">' + esc(r.category) + ' · ' + humanSize(r.size) + ' · ' + r.seeders + ' seeders, ' +
            r.leechers + ' leechers · ' + age(r.added) + '</div>' +
            (tags ? '<div>' + tags + '</div>' : '') +
            (r.warning ? '<div class="jd-warn">⚠ ' + esc(r.warning) + '</div>' : '') +
            '<div class="jd-act"></div>' +
            '</button>';
    }

    function moreLabel(n, open) {
        return open ? '<b>Hide</b><span>copies</span>' : '<b>+' + n + '</b><span>' + (n === 1 ? 'copy' : 'copies') + '</span>';
    }

    // Shows or hides the other copies of a listing. They are drawn the first time they are opened.
    function toggleCopies(btn) {
        var i = parseInt(btn.getAttribute('data-more'), 10);
        var r = state.results[i];
        var box = overlay.querySelector('[data-copies="' + i + '"]');
        if (!r || !box) { return; }
        var open = !/(^| )jd-open( |$)/.test(box.className);
        if (open && !box.firstChild) {
            var html = '';
            for (var c = 0; c < r.copies.length; c++) {
                html += resultRow(r.copies[c], 'data-i="' + i + '" data-c="' + c + '"', true);
            }
            box.innerHTML = html;
        }
        (open ? addClass : removeClass)(box, 'jd-open');
        btn.innerHTML = moreLabel(r.copies.length, open);
        btn.setAttribute('aria-expanded', open ? 'true' : 'false');
        if (!open && state.armed && box.contains(state.armed)) { disarm(); }
    }

    function rowResult(row, results) {
        var r = results[parseInt(row.getAttribute('data-i'), 10)];
        var c = row.getAttribute('data-c');
        return r && c !== null ? (r.copies || [])[parseInt(c, 10)] : r;
    }

    function rowAction(row) {
        var r = rowResult(row, state.results);
        if (!r || row.className.indexOf('jd-sending') >= 0 || row.className.indexOf('jd-sent') >= 0) {
            return;
        }
        if (state.armed !== row) {
            disarm();
            state.armed = row;
            removeClass(row, 'jd-failed');
            addClass(row, 'jd-armed');
            row.querySelector('.jd-act').textContent = 'Press OK again to send this to the seedbox.';
            return;
        }
        state.armed = null;
        removeClass(row, 'jd-armed');
        addClass(row, 'jd-sending');
        row.querySelector('.jd-act').textContent = 'Sending…';
        api('POST', 'JellyDay/Grab', { Id: r.id }, function (err, data) {
            removeClass(row, 'jd-sending');
            var act = row.querySelector('.jd-act');
            if (err) {
                addClass(row, 'jd-failed');
                act.textContent = 'Failed: ' + err;
            } else {
                addClass(row, 'jd-sent');
                act.textContent = '✓ Sent to the seedbox: ' + ((data && data.directory) || '') + '. Follow it on the Downloads tab.';
            }
        });
    }

    function backToSearch() {
        if (state.q) {
            search();
            return;
        }
        state.view = 'search';
        stopTimer();
        syncToggles();
        message('');
        renderResults();
    }

    function stopTimer() {
        if (dlTimer) {
            clearInterval(dlTimer);
            dlTimer = null;
        }
    }

    function showDownloads() {
        state.view = 'downloads';
        disarm();
        syncToggles();
        overlay.querySelector('.jd-list').innerHTML = '';
        message('Loading downloads\u2026');
        loadDownloads();
        stopTimer();
        dlTimer = setInterval(loadDownloads, 5000);
    }

    function loadDownloads() {
        api('GET', 'JellyDay/Downloads', null, function (err, data) {
            if (!overlay || state.view !== 'downloads') { return; }
            if (err) {
                message(err, true);
                return;
            }
            var list = (data && data.downloads) || [];
            var busy = 0;
            for (var i = 0; i < list.length; i++) { if (list[i].progress < 1) { busy++; } }
            message(list.length ? list.length + ' sent to the seedbox, ' + busy + ' still downloading.' : 'Nothing has been sent yet.');
            renderDownloads(list);
        });
    }

    function duration(s) {
        if (s < 60) { return Math.max(1, Math.round(s)) + ' s'; }
        if (s < 3600) { return Math.round(s / 60) + ' min'; }
        if (s < 86400) { return Math.floor(s / 3600) + ' h ' + Math.round((s % 3600) / 60) + ' min'; }
        return Math.round(s / 86400) + ' days';
    }

    function renderDownloads(list) {
        var box = overlay.querySelector('.jd-list');
        // Keep the remote's place across refreshes.
        var focused = document.activeElement;
        var focusIndex = focused && focused.getAttribute && focused.getAttribute('data-d') !== null ? parseInt(focused.getAttribute('data-d'), 10) : -1;
        var scroll = box.scrollTop;
        var html = '';
        for (var i = 0; i < list.length; i++) {
            var d = list[i];
            var pct = Math.floor((d.progress || 0) * 1000) / 10;
            var bits = [esc(d.status), pct + '%', humanSize(d.completed) + ' of ' + humanSize(d.size)];
            if (d.downRate > 0) { bits.push(humanSize(d.downRate) + '/s'); }
            if (d.eta) { bits.push(duration(d.eta) + ' left'); }
            if (d.requestedBy) { bits.push('sent by ' + esc(d.requestedBy)); }
            html += '<button type="button" class="jd-f jd-row jd-dl" data-d="' + i + '">' +
                '<div class="jd-name">' + esc(d.name) + '</div>' +
                '<div class="jd-meta">' + bits.join(' \u00b7 ') + '</div>' +
                '<div class="jd-bar"><div class="' + (d.progress >= 1 ? 'jd-done' : '') + '" style="width:' + pct + '%"></div></div>' +
                (d.message ? '<div class="jd-warn">' + esc(d.message) + '</div>' : '') +
                '</button>';
        }
        box.innerHTML = html;
        box.scrollTop = scroll;
        if (focusIndex >= 0) {
            var again = box.querySelector('[data-d="' + Math.min(focusIndex, list.length - 1) + '"]');
            if (again) { try { again.focus(); } catch (e) { /* ignore */ } }
        }
    }

    function disarm() {
        if (state.armed) {
            removeClass(state.armed, 'jd-armed');
            var act = state.armed.querySelector('.jd-act');
            if (act) { act.textContent = ''; }
            state.armed = null;
        }
    }

    function activate(el) {
        if (!el) { return; }
        if (el.id === 'jd-q') {
            search();
            return;
        }
        var act = el.getAttribute('data-act');
        if (act === 'search') { search(); return; }
        if (act === 'filters') { openSheet(); return; }
        if (act === 'sheetdone') { closeSheet(true); return; }
        if (act === 'downloads') {
            if (sheetOpen()) { closeSheet(false); }
            showDownloads();
            return;
        }
        if (act === 'close') { close(); return; }
        var filter = false;
        if (act === 'free') { state.free = !state.free; filter = true; }
        if (el.hasAttribute('data-res')) { state.res = toggleRes(state.res, el.getAttribute('data-res')); filter = true; }
        if (el.hasAttribute('data-type')) { state.type = el.getAttribute('data-type'); filter = true; }
        if (filter) {
            // In the phone sheet, collect the changes and search once when it closes.
            if (sheetOpen()) { state.sheetDirty = true; syncToggles(); } else { backToSearch(); }
            return;
        }
        if (el.hasAttribute('data-more')) { toggleCopies(el); return; }
        if (el.hasAttribute('data-gtoggle')) {
            if (toggleGroup(el, overlay)) {
                loadFullTitle(el, state.results, searchParams(state.type, state.res, state.free), function (out, key) {
                    if (!overlay || state.view !== 'search') { return; }
                    var hadFocus = document.activeElement && document.activeElement.getAttribute('data-gkey') === key;
                    state.results = out;
                    renderResults(true);
                    var card = overlay.querySelector('[data-gkey="' + key.replace(/"/g, '') + '"]');
                    if (card && hadFocus) { focusEl(card); }
                });
            }
            if (state.armed && !(state.armed.offsetWidth || state.armed.offsetHeight)) { disarm(); }
            return;
        }
        if (el.hasAttribute('data-eps')) {
            toggleEpisodes(el, overlay);
            if (state.armed && !(state.armed.offsetWidth || state.armed.offsetHeight)) { disarm(); }
            return;
        }
        if (el.hasAttribute('data-i')) { rowAction(el); }
    }

    function onClick(e) {
        var el = e.target;
        if (el && el.className === 'jd-backdrop') {
            e.preventDefault();
            closeSheet(true);
            return;
        }
        while (el && el !== overlay && !(el.className && String(el.className).indexOf('jd-f') >= 0)) {
            el = el.parentNode;
        }
        if (el && el !== overlay && el.id !== 'jd-q') {
            e.preventDefault();
            activate(el);
        }
    }

    // ---------- remote / keyboard navigation ----------

    function focusEl(el) {
        if (!el) { return; }
        if (state.armed && state.armed !== el) { disarm(); }
        try { el.focus(); } catch (e) { /* ignore */ }
        var list = overlay.querySelector('.jd-list');
        if (list.contains(el)) {
            var lr = list.getBoundingClientRect();
            var er = el.getBoundingClientRect();
            // Show the show's header (and season heading) along with the first row under it.
            var top = er.top;
            var item = el;
            while (item.parentNode !== list) { item = item.parentNode; }
            var prev = item.previousElementSibling;
            while (prev && !/(^| )jd-f( |$)/.test(prev.className) && er.bottom - prev.getBoundingClientRect().top < lr.height - 40) {
                top = prev.getBoundingClientRect().top;
                prev = prev.previousElementSibling;
            }
            if (er.bottom > lr.bottom - 20) {
                list.scrollTop += er.bottom - lr.bottom + 40;
            } else if (top < lr.top + 10) {
                list.scrollTop -= lr.top - top + 20;
            }
        }
    }

    function move(dir) {
        var items = overlay.querySelectorAll('.jd-f');
        var cur = document.activeElement;
        if (!cur || !overlay.contains(cur)) {
            focusEl(items[0]);
            return;
        }
        // In the result list, up and down go to the previous or next row, whatever headers lie between.
        var list = overlay.querySelector('.jd-list');
        if ((dir === KEY.UP || dir === KEY.DOWN) && list.contains(cur)) {
            var from = cur.hasAttribute('data-more') ? cur.parentNode.querySelector('.jd-row') : cur;
            var all = list.querySelectorAll('.jd-group, .jd-row, .jd-epbtn');
            var rows = [];
            for (var v = 0; v < all.length; v++) {
                if (all[v].offsetWidth || all[v].offsetHeight) { rows.push(all[v]); }
            }
            for (var r = 0; r < rows.length; r++) {
                if (rows[r] === from) {
                    var next = rows[dir === KEY.UP ? r - 1 : r + 1];
                    if (next) { focusEl(next); return; }
                    break;
                }
            }
        }
        var a = cur.getBoundingClientRect();
        var ax = (a.left + a.right) / 2;
        var ay = (a.top + a.bottom) / 2;
        var best = null;
        var bestScore = Infinity;
        for (var i = 0; i < items.length; i++) {
            var el = items[i];
            if (el === cur) { continue; }
            var b = el.getBoundingClientRect();
            if (b.width === 0 && b.height === 0) { continue; }
            var bx = (b.left + b.right) / 2;
            var by = (b.top + b.bottom) / 2;
            var main;
            var side;
            if (dir === KEY.DOWN) { if (b.top < a.bottom - 4) { continue; } main = b.top - a.bottom; side = Math.abs(bx - ax); }
            else if (dir === KEY.UP) { if (b.bottom > a.top + 4) { continue; } main = a.top - b.bottom; side = Math.abs(bx - ax); }
            else if (dir === KEY.RIGHT) { if (b.left < a.right - 4 || Math.abs(by - ay) > Math.max(a.height, b.height)) { continue; } main = b.left - a.right; side = Math.abs(by - ay); }
            else { if (b.right > a.left + 4 || Math.abs(by - ay) > Math.max(a.height, b.height)) { continue; } main = a.left - b.right; side = Math.abs(by - ay); }
            var score = Math.max(0, main) + side * 0.3;
            if (dir === KEY.UP || dir === KEY.DOWN) { score = Math.max(0, main) * 2 + side * 0.15; }
            if (score < bestScore) { bestScore = score; best = el; }
        }
        if (best) {
            focusEl(best);
        }
    }

    function isBack(e) {
        var k = e.keyCode || e.which;
        return k === KEY.ESC || k === KEY.WEBOS_BACK || k === KEY.TIZEN_BACK || k === KEY.BROWSER_BACK ||
            e.key === 'GoBack' || e.key === 'BrowserBack' ||
            (k === KEY.BACKSPACE && document.activeElement && document.activeElement.id !== 'jd-q');
    }

    function onKey(e) {
        if (!overlay) {
            return;
        }
        // While the screen is open, Jellyfin must not react to keys behind it.
        e.stopPropagation();
        var k = e.keyCode || e.which;
        var inInput = document.activeElement && document.activeElement.id === 'jd-q';
        if (isBack(e)) {
            e.preventDefault();
            if (sheetOpen()) { closeSheet(true); } else if (state.armed) { disarm(); } else { close(); }
            return;
        }
        if (k === KEY.ENTER) {
            e.preventDefault();
            activate(document.activeElement);
            return;
        }
        if (k === KEY.UP || k === KEY.DOWN || ((k === KEY.LEFT || k === KEY.RIGHT) && !inInput)) {
            e.preventDefault();
            move(k);
            return;
        }
        if ((k === KEY.LEFT || k === KEY.RIGHT) && inInput) {
            var input = document.activeElement;
            var atEnd = input.selectionStart === input.value.length && input.selectionEnd === input.value.length;
            var atStart = input.selectionStart === 0 && input.selectionEnd === 0;
            if ((k === KEY.RIGHT && atEnd) || (k === KEY.LEFT && atStart)) {
                e.preventDefault();
                move(k);
            }
        }
    }

    function swallow(e) {
        if (overlay) {
            e.stopPropagation();
        }
    }

    // ---------- a "Torrents" section on Jellyfin's own search page ----------
    //
    // Jellyfin has no server-side hook for adding non-library results to its search, so the script watches
    // for the search page (its text box, .searchfields-txtSearch, works in every layout) and adds a section
    // after Jellyfin's own Movies/Shows/... sections. React owns those, so the section is kept as the page's
    // last child instead of being put inside them.

    var SS_LIMIT = 10;
    var SS_DELAY = 700;
    var ss = { q: '', results: [], err: null, loading: false, seq: 0, el: null, page: null, observer: null, armed: null, timer: null, cache: {}, cacheKeys: [] };

    function ssEnabled() {
        return !standalone && status && status.allowed && status.showInSearch && status.canSearch;
    }

    function ssAddStyles() {
        if (document.getElementById('jd-ss-style')) {
            return;
        }
        var css = [
            '.jd-ss .jd-ss-hint{font-size:.8em;font-weight:normal;opacity:.6;margin-left:.8em;}',
            '.jd-ss-row{display:block;box-sizing:border-box;width:100%;text-align:left;margin:0 0 .6em;padding:.7em 1em;border-radius:.4em;',
            'border:2px solid transparent;background:rgba(255,255,255,.06);color:inherit;font:inherit;cursor:pointer;}',
            '.jd-ss-row:hover{background:rgba(255,255,255,.1);}',
            '.jd-ss-row{border-left-width:.35em;}',
            '.jd-ss-line{display:-webkit-flex;display:flex;-webkit-align-items:stretch;align-items:stretch;margin:0 0 .6em;}',
            '.jd-ss-line>.jd-ss-row{-webkit-flex:1;flex:1;min-width:0;margin:0;}',
            '.jd-ss-copiesbtn{-webkit-flex:0 0 4.5em;flex:0 0 4.5em;margin-left:.5em;border-radius:.4em;border:2px solid transparent;background:rgba(255,255,255,.06);color:inherit;font:inherit;cursor:pointer;text-align:center;}',
            '.jd-ss-copiesbtn b{display:block;font-size:1.2em;}',
            '.jd-ss-copiesbtn span{display:block;font-size:.7em;opacity:.65;}',
            '.jd-ss-copiesbtn:hover{background:rgba(255,255,255,.1);}',
            '.jd-ss-copiesbtn:focus{outline:none;background:rgba(0,164,220,.22);border-color:#00a4dc;}',
            '.jd-ss-epbtn{display:block;margin:0 0 .6em;padding:.5em 1em;border-radius:.4em;border:2px solid transparent;background:rgba(255,255,255,.06);color:#29b6f6;font:inherit;font-weight:600;cursor:pointer;}',
            '.jd-ss-epbtn:hover{background:rgba(255,255,255,.1);}',
            '.jd-ss-epbtn:focus{outline:none;background:rgba(0,164,220,.22);border-color:#00a4dc;}',
            '.jd-ss-epbox{display:none;margin-left:1.2em;}',
            '.jd-ss-epbox.jd-open{display:block;}',
            '.jd-ss-copies{display:none;margin:-.2em 0 .8em 2em;}',
            '.jd-ss-copies.jd-open{display:block;}',
            '.jd-ss-copy{padding:.5em .9em;font-size:.92em;}',
            '.jd-ss-group{display:-webkit-flex;display:flex;box-sizing:border-box;width:100%;text-align:left;margin:0 0 .6em;padding:.7em;border-radius:.4em;background:rgba(255,255,255,.04);border:2px solid transparent;border-left:.35em solid #78909c;color:inherit;font:inherit;cursor:pointer;}',
            '.jd-ss-group:hover{background:rgba(255,255,255,.1);}',
            '.jd-ss-group:focus{outline:none;background:rgba(0,164,220,.22);border-color:#00a4dc;}',
            '.jd-ss-gsum{margin-top:.4em;font-size:.85em;font-weight:600;opacity:.85;}',
            '.jd-ss-gbody{display:none;margin:0 0 1em 1.2em;}',
            '.jd-ss-gbody.jd-open{display:block;}',
            '.jd-ss-poster{-webkit-flex:0 0 6em;flex:0 0 6em;width:6em;height:9em;border-radius:.3em;overflow:hidden;margin-right:1em;}',
            '.jd-ss-poster img{display:block;width:100%;height:100%;object-fit:cover;}',
            '.jd-ss-ginfo{-webkit-flex:1;flex:1;min-width:0;}',
            '.jd-ss-kind{font-size:.75em;font-weight:700;text-transform:uppercase;letter-spacing:.08em;}',
            '.jd-ss-gtitle{font-size:1.3em;font-weight:600;margin:.15em 0 .35em;}',
            '.jd-ss-overview{opacity:.75;font-size:.9em;line-height:1.4;display:-webkit-box;-webkit-line-clamp:4;-webkit-box-orient:vertical;overflow:hidden;}',
            '.jd-ss-season{font-weight:700;margin:.7em 0 .4em .2em;}',
            '.jd-ss-eps{float:right;margin:0 0 .3em .8em;}',
            '.jd-ss-fld{display:inline-block;margin-left:.5em;padding:.15em .6em;border-radius:.3em;background:rgba(255,255,255,.1);text-align:center;font-size:1.1em;font-weight:700;min-width:3.5em;}',
            '.jd-ss-fld>span{display:block;font-size:.55em;font-weight:600;opacity:.65;text-transform:uppercase;letter-spacing:.08em;}',
            '.jd-ss-row:focus{outline:none;background:rgba(0,164,220,.22);border-color:#00a4dc;}',
            '.jd-ss-name{font-weight:600;word-break:break-all;}',
            '.jd-ss-meta{margin-top:.3em;opacity:.7;font-size:.9em;}',
            '.jd-ss-tag{display:inline-block;margin:.35em .35em 0 0;padding:.05em .45em;border-radius:.25em;background:rgba(255,255,255,.12);font-size:.8em;}',
            '.jd-ss-tag.jd-fl{background:#2e7d32;color:#fff;}',
            '.jd-ss-warn{margin-top:.3em;color:#ffb74d;font-size:.9em;}',
            '.jd-ss-act{display:none;margin-top:.45em;font-weight:600;color:#00a4dc;}',
            '.jd-armed .jd-ss-act,.jd-sent .jd-ss-act,.jd-failed .jd-ss-act,.jd-sending .jd-ss-act{display:block;}',
            '.jd-ss-row.jd-armed{border-color:#00a4dc;}',
            '.jd-sent .jd-ss-act{color:#81c784;}',
            '.jd-failed .jd-ss-act{color:#ff8a80;}',
            '.jd-ss-msg{opacity:.75;margin:0 0 .8em;}',
            '.jd-ss-msg.jd-err{color:#ff8a80;opacity:1;}',
            '.jd-ss-more{display:inline-block;margin:.2em 0 1em;padding:.6em 1.2em;border-radius:.4em;border:2px solid transparent;',
            'background:rgba(255,255,255,.1);color:inherit;font:inherit;cursor:pointer;}',
            '.jd-ss-more:focus{outline:none;border-color:#00a4dc;background:rgba(0,164,220,.22);}'
        ].join('');
        var style = document.createElement('style');
        style.id = 'jd-ss-style';
        style.appendChild(document.createTextNode(css));
        (document.head || document.documentElement).appendChild(style);
    }

    // Jellyfin's search box, if the search page is showing. Old pages can stay in the DOM, hidden.
    function ssInput() {
        var inputs = document.querySelectorAll('input.searchfields-txtSearch');
        for (var i = 0; i < inputs.length; i++) {
            if (visible(inputs[i])) { return inputs[i]; }
        }
        return null;
    }

    // The element holding the search box and the result sections.
    function ssPageOf(input) {
        var el = input;
        while (el && el !== document.body) {
            if (el.className && (' ' + el.className + ' ').indexOf(' searchFields ') >= 0) {
                return el.parentNode;
            }
            el = el.parentNode;
        }
        return null;
    }

    function ssRemove() {
        if (ss.observer) { ss.observer.disconnect(); ss.observer = null; }
        if (ss.el && ss.el.parentNode) { ss.el.parentNode.removeChild(ss.el); }
        ss.el = null;
        ss.page = null;
    }

    // Keep the section after Jellyfin's own sections, which React adds and replaces as the query changes.
    function ssPlace() {
        if (!ss.el || !ss.page) { return; }
        if (ss.el.parentNode !== ss.page || ss.page.lastChild !== ss.el) {
            ss.page.appendChild(ss.el);
        }
    }

    function ssSync() {
        var input = ssEnabled() ? ssInput() : null;
        var query = input ? input.value.replace(/^\s+|\s+$/g, '') : '';
        if (!input || query.length < 2) {
            ss.seq++;
            ss.q = '';
            ss.loading = false;
            ssRemove();
            return;
        }
        var page = ssPageOf(input);
        if (!page) { return; }
        if (page !== ss.page || !ss.el) {
            ssRemove();
            ssAddStyles();
            ss.page = page;
            ss.el = document.createElement('div');
            ss.el.className = 'verticalSection jd-ss';
            ss.el.addEventListener('click', ssClick, false);
            if (window.MutationObserver) {
                ss.observer = new MutationObserver(ssPlace);
                ss.observer.observe(page, { childList: true });
            }
            ss.q = '';
        }
        ssPlace();
        if (query !== ss.q) {
            ss.q = query;
            ssSearch(query);
        }
    }

    function ssSearch(query) {
        openKeys['jd-ss'] = {};
        var seq = ++ss.seq;
        ss.armed = null;
        if (ss.cache[ssKey(query)] && Date.now() - ss.cache[ssKey(query)].at < 5 * 60000) {
            ss.loading = false;
            ss.err = null;
            ss.results = ss.cache[ssKey(query)].results;
            ssRender();
            return;
        }
        ss.loading = true;
        ss.err = null;
        ss.results = [];
        ssRender();
        api('GET', 'JellyDay/Search?q=' + encodeURIComponent(query) + resParam(state.res), null, function (err, data) {
            if (seq !== ss.seq) { return; } // the user typed something else meanwhile
            ss.loading = false;
            ss.err = err;
            ss.results = err ? [] : (data && data.results) || [];
            if (!err) {
                ss.cache[ssKey(query)] = { at: Date.now(), results: ss.results };
                ss.cacheKeys.push(ssKey(query));
                if (ss.cacheKeys.length > 20) { delete ss.cache[ss.cacheKeys.shift()]; }
            }
            ssRender();
        });
    }

    function ssRender() {
        if (!ss.el) { return; }
        // Keep the remote's place if the section is redrawn while a row has focus.
        var focusedRow = ss.el.contains(document.activeElement) ? document.activeElement.getAttribute('data-ss') : null;
        var focusedCard = ss.el.contains(document.activeElement) ? document.activeElement.getAttribute('data-gkey') : null;
        var html = '<h2 class="sectionTitle sectionTitle-cards padded-left padded-right">Torrents' +
            '<span class="jd-ss-hint">from TorrentDay' + (state.res ? ' · ' + esc(resLabel(state.res)) + ' only' : '') + '</span></h2><div class="padded-left padded-right">';
        if (ss.loading) {
            html += '<div class="jd-ss-msg">Searching TorrentDay for “' + esc(ss.q) + '”…</div>';
        } else if (ss.err) {
            html += '<div class="jd-ss-msg jd-err">' + esc(ss.err) + '</div>';
        } else if (!ss.results.length) {
            html += '<div class="jd-ss-msg">No ' + (state.res ? esc(resLabel(state.res)) + ' ' : '') + 'torrents found for “' + esc(ss.q) + '”.</div>';
        } else {
            html += '<div class="jd-ss-msg">Open a title, then press OK (or click) twice on a torrent to send it to the seedbox.</div><div class="jd-ss-list">';
            html += listHtml(ss.results, SS_LIMIT, 'jd-ss', function (r, i) {
                var n = (r.copies || []).length;
                return '<div class="jd-ss-line">' + ssRow(r, 'data-ss="' + i + '"', false) +
                    (n ? '<button type="button" class="jd-ss-copiesbtn" data-ss-copies="' + i + '" aria-expanded="false">' + moreLabel(n, false) + '</button>' : '') +
                    '</div>' + (n ? '<div class="jd-ss-copies" data-ss-box="' + i + '"></div>' : '');
            });
            html += '</div>';
            html += '<button type="button" class="jd-ss-more" data-ss-more="1">' +
                (groupCount(ss.results) > SS_LIMIT ? 'Show all ' + groupCount(ss.results) + ' titles' : 'Open in Jelly Day') + '</button>';
        }
        html += '</div>';
        ss.el.innerHTML = html;
        fillMeta(ss.el);
        var only = singleCard(ss.el);
        if (only) { ssToggleCard(only); }
        if (focusedCard !== null) {
            var card = ss.el.querySelector('[data-gkey="' + focusedCard.replace(/"/g, '') + '"]');
            if (card) { try { card.focus(); } catch (e3) { /* ignore */ } }
        } else if (focusedRow !== null) {
            var again = ss.el.querySelector('[data-ss="' + focusedRow + '"]') || ss.el.querySelector('.jd-ss-row, .jd-ss-more');
            if (again) { try { again.focus(); } catch (e) { /* ignore */ } }
        }
    }

    function ssKey(query) {
        return state.res + '|' + query.toLowerCase();
    }

    function ssRow(r, attrs, isCopy) {
        var tags = '';
        for (var t = 0; t < (r.tags || []).length; t++) {
            tags += '<span class="jd-ss-tag' + (r.tags[t] === 'FREELEECH' ? ' jd-fl' : '') + '">' + esc(r.tags[t]) + '</span>';
        }
        return '<button type="button" class="jd-ss-row' + (isCopy ? ' jd-ss-copy' : '') + '" ' + attrs + ' style="border-left-color:' + kindColor(r.kind) + '">' +
            (isCopy ? '' : episodeFields(r, 'jd-ss')) +
            '<div class="jd-ss-name">' + esc(r.name) + '</div>' +
            '<div class="jd-ss-meta">' + esc(r.category) + ' · ' + humanSize(r.size) + ' · ' + r.seeders + ' seeders · ' + age(r.added) + '</div>' +
            (tags ? '<div>' + tags + '</div>' : '') +
            (r.warning ? '<div class="jd-ss-warn">⚠ ' + esc(r.warning) + '</div>' : '') +
            '<div class="jd-ss-act"></div>' +
            '</button>';
    }

    function ssToggleCopies(btn) {
        var i = parseInt(btn.getAttribute('data-ss-copies'), 10);
        var r = ss.results[i];
        var box = ss.el.querySelector('[data-ss-box="' + i + '"]');
        if (!r || !box) { return; }
        var open = !/(^| )jd-open( |$)/.test(box.className);
        if (open && !box.firstChild) {
            var html = '';
            for (var c = 0; c < r.copies.length; c++) {
                html += ssRow(r.copies[c], 'data-ss="' + i + '" data-ssc="' + c + '"', true);
            }
            box.innerHTML = html;
        }
        (open ? addClass : removeClass)(box, 'jd-open');
        btn.innerHTML = moreLabel(r.copies.length, open);
        btn.setAttribute('aria-expanded', open ? 'true' : 'false');
        if (!open && ss.armed && box.contains(ss.armed)) { ssDisarm(); }
    }

    function ssToggleCard(el) {
        if (toggleGroup(el, ss.el)) {
            var q = ss.q;
            loadFullTitle(el, ss.results, searchParams('', state.res, false), function (out) {
                if (!ss.el || ss.q !== q) { return; }
                ss.results = out;
                ss.armed = null;
                ssRender();
            });
        }
        if (ss.armed && !(ss.armed.offsetWidth || ss.armed.offsetHeight)) { ssDisarm(); }
    }

    function ssDisarm() {
        if (ss.armed) {
            removeClass(ss.armed, 'jd-armed');
            ss.armed.querySelector('.jd-ss-act').textContent = '';
            ss.armed = null;
        }
    }

    function ssClick(e) {
        var el = e.target;
        while (el && el !== ss.el && !(el.getAttribute && (el.hasAttribute('data-ss') || el.hasAttribute('data-ss-more') || el.hasAttribute('data-ss-copies') || el.hasAttribute('data-eps') || el.hasAttribute('data-gtoggle')))) {
            el = el.parentNode;
        }
        if (!el || el === ss.el) { return; }
        e.preventDefault();
        e.stopPropagation();
        if (el.hasAttribute('data-ss-more')) {
            ssDisarm();
            state.q = ss.q;
            state.type = '';
            state.free = false;
            state.view = 'search';
            state.results = ss.results;
            open();
            return;
        }
        if (el.hasAttribute('data-ss-copies')) {
            ssToggleCopies(el);
            return;
        }
        if (el.hasAttribute('data-gtoggle')) {
            ssToggleCard(el);
            return;
        }
        if (el.hasAttribute('data-eps')) {
            toggleEpisodes(el, ss.el);
            if (ss.armed && !(ss.armed.offsetWidth || ss.armed.offsetHeight)) { ssDisarm(); }
            return;
        }
        var r = ss.results[parseInt(el.getAttribute('data-ss'), 10)];
        if (r && el.hasAttribute('data-ssc')) { r = (r.copies || [])[parseInt(el.getAttribute('data-ssc'), 10)]; }
        if (!r || el.className.indexOf('jd-sending') >= 0 || el.className.indexOf('jd-sent') >= 0) {
            return;
        }
        var act = el.querySelector('.jd-ss-act');
        if (ss.armed !== el) {
            ssDisarm();
            ss.armed = el;
            removeClass(el, 'jd-failed');
            addClass(el, 'jd-armed');
            act.textContent = status && !status.canSend ? 'An admin needs to set up the seedbox (rtorrent) first.' : 'Press OK again to send this to the seedbox.';
            return;
        }
        ss.armed = null;
        removeClass(el, 'jd-armed');
        addClass(el, 'jd-sending');
        act.textContent = 'Sending…';
        api('POST', 'JellyDay/Grab', { Id: r.id }, function (err, data) {
            removeClass(el, 'jd-sending');
            if (err) {
                addClass(el, 'jd-failed');
                act.textContent = 'Failed: ' + err;
            } else {
                addClass(el, 'jd-sent');
                act.textContent = '✓ Sent to the seedbox: ' + ((data && data.directory) || '') + '.';
            }
        });
    }

    // Moving off an armed row cancels it, like on the Jelly Day screen.
    document.addEventListener('focusin', function (e) {
        if (ss.armed && e.target !== ss.armed) { ssDisarm(); }
    }, false);

    // Search shortly after typing stops, like Jellyfin does for its own sections.
    document.addEventListener('input', function (e) {
        var t = e.target;
        if (!t || !t.className || String(t.className).indexOf('searchfields-txtSearch') < 0) { return; }
        if (ss.timer) { clearTimeout(ss.timer); }
        ss.timer = setTimeout(function () { ss.timer = null; ssSync(); }, SS_DELAY);
    }, true);

    // ---------- start ----------

    window.addEventListener('keydown', onKey, true);
    window.addEventListener('keyup', swallow, true);
    window.addEventListener('keypress', swallow, true);
    window.addEventListener('popstate', function () { if (overlay && !standalone) { close(); } }, false);

    window.JellyDay = { open: open, close: close };

    if (standalone) {
        var start = function () {
            open();
            if (!getToken()) {
                message('Sign in to Jellyfin in this browser first, then come back to this page.', true);
            } else {
                api('GET', 'JellyDay/Status', null, function (err, data) {
                    status = err ? null : data;
                    if (err) { message(err, true); }
                    else if (!status.allowed) { message('Your Jellyfin account isn’t allowed to use Jelly Day. Ask the server admin.', true); }
                    else if (!status.canSearch) { message('An admin needs to add the TorrentDay cookie on the Jelly Day settings page first.', true); }
                });
            }
        };
        if (document.body) { start(); } else { document.addEventListener('DOMContentLoaded', start, false); }
        return;
    }

    // ---------- diagnostics (admin setting, for troubleshooting TV apps) ----------

    var diagKeys = [];
    var diagEl = null;

    function describe(el) {
        if (!el || el === document.body) { return el ? 'body' : 'none'; }
        var c = (el.className && el.className.toString ? el.className.toString() : '').replace(/\s+/g, '.');
        return el.tagName.toLowerCase() + (c ? '.' + c.slice(0, 60) : '');
    }

    function rectOf(el) {
        if (!el) { return '-'; }
        var r = el.getBoundingClientRect();
        return Math.round(r.left) + ',' + Math.round(r.top) + ' ' + Math.round(r.width) + 'x' + Math.round(r.height);
    }

    function updateDiagnostics() {
        if (standalone || !status || !status.diagnostics) {
            if (diagEl && diagEl.parentNode) { diagEl.parentNode.removeChild(diagEl); }
            diagEl = null;
            return;
        }
        if (!diagEl || !diagEl.parentNode) {
            diagEl = document.createElement('pre');
            diagEl.id = 'jd-diag';
            diagEl.style.cssText = 'position:fixed;left:8px;bottom:8px;z-index:100000;margin:0;padding:8px 10px;max-width:70%;' +
                'background:rgba(0,0,0,.85);color:#9f9;font:14px/1.35 monospace;white-space:pre-wrap;pointer-events:none;border-radius:6px;';
            document.body.appendChild(diagEl);
        }
        var btn = document.querySelector('.jd-headerbtn');
        var search = document.querySelector('.headerSearchButton');
        var user = document.querySelector('.headerUserButton');
        var lines = [
            'Jelly Day diag  server ' + status.version + '  script ' + SCRIPT_BUILD,
            'UA: ' + navigator.userAgent,
            'html: ' + document.documentElement.className + '  font ' + getComputedStyle(document.documentElement).fontSize +
                '  view ' + window.innerWidth + 'x' + window.innerHeight,
            'button: ' + (btn ? describe(btn) + '  ' + rectOf(btn) + '  inner ' + btn.innerHTML.slice(0, 50) : 'none') +
                (document.querySelector('.jd-fab') ? '  (fab)' : ''),
            'search: ' + rectOf(search) + '   user: ' + rectOf(user),
            'focus: ' + describe(document.activeElement),
            'keys: ' + diagKeys.join('  ')
        ];
        diagEl.textContent = lines.join('\n');
    }

    window.addEventListener('keydown', function (e) {
        if (!status || !status.diagnostics) { return; }
        var before = describe(document.activeElement).slice(0, 30);
        var k = e.keyCode || e.which;
        setTimeout(function () {
            diagKeys.push(k + (e.key ? '/' + e.key : '') + ' ' + before + ' -> ' + describe(document.activeElement).slice(0, 30));
            if (diagKeys.length > 4) { diagKeys.shift(); }
            updateDiagnostics();
        }, 150);
    }, true);

    addStyles();
    setInterval(function () {
        refreshStatus();
        ensureButton();
        if (!ss.timer) { ssSync(); }
        updateDiagnostics();
    }, 1500);
    refreshStatus();
})();

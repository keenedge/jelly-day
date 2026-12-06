/*
 * Tor2Jelly for jellyfin-web.
 *
 * Adds a search button to Jellyfin's top bar and a full-screen search screen that works with a mouse,
 * a keyboard or a TV remote (LG webOS loads this same web interface from the server).
 *
 * Written as plain ES5 with XMLHttpRequest on purpose: older LG TVs run an old Chromium.
 * Holds no secrets: it only calls /Tor2Jelly/Search and /Tor2Jelly/Grab with the user's own Jellyfin token.
 */
(function () {
    'use strict';

    if (window.__tor2jelly) {
        return;
    }
    window.__tor2jelly = true;

    var SCRIPT_BUILD = '1.1.3';
    var statusAt = 0;
    var KEY = { LEFT: 37, UP: 38, RIGHT: 39, DOWN: 40, ENTER: 13, ESC: 27, BACKSPACE: 8, WEBOS_BACK: 461, TIZEN_BACK: 10009, BROWSER_BACK: 166 };
    var ICON = '<svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true" focusable="false"><path fill="currentColor" d="M5 20h14v-2H5v2zm7-3l6-6h-4V3h-4v8H6l6 6z"/></svg>';

    var root = findRoot();
    var standalone = !!window.Tor2JellyStandalone;
    var status = null;
    var statusToken = null;
    var overlay = null;
    var lastFocus = null;
    var noHeaderSince = 0;
    var state = { q: '', type: '', free: false, results: [], armed: null, busy: false, view: 'search' };
    var dlTimer = null;
    var SEARCH_HINT = 'Pick a result, then press OK (or click) twice to send it to the seedbox. Back closes this screen.';
    var DL_HINT = 'What has been sent to the seedbox, refreshed every few seconds. Back closes this screen.';

    // ---------- plumbing ----------

    function findRoot() {
        var scripts = document.getElementsByTagName('script');
        for (var i = scripts.length - 1; i >= 0; i--) {
            var src = scripts[i].src || '';
            var at = src.indexOf('Tor2Jelly/ClientScript');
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

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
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
        if (document.getElementById('t2j-style')) {
            return;
        }
        var css = [
            '#t2j-overlay{position:fixed;left:0;top:0;right:0;bottom:0;z-index:99999;background:#101418;color:#eee;',
            'font-family:inherit;font-size:20px;display:-webkit-box;display:-webkit-flex;display:flex;-webkit-box-orient:vertical;-webkit-flex-direction:column;flex-direction:column;}',
            '#t2j-overlay *{box-sizing:border-box;}',
            '.t2j-top{padding:24px 3% 12px;display:-webkit-flex;display:flex;-webkit-flex-wrap:wrap;flex-wrap:wrap;-webkit-align-items:center;align-items:center;}',
            '.t2j-top>*{margin:6px 10px 6px 0;}',
            '.t2j-title{font-size:28px;font-weight:600;margin-right:24px;color:#00a4dc;}',
            '#t2j-q{-webkit-flex:1 1 320px;flex:1 1 320px;min-width:200px;font-size:24px;padding:12px 16px;border-radius:8px;border:3px solid #444;background:#1c2228;color:#fff;}',
            '.t2j-btn2{font-size:20px;padding:12px 18px;border-radius:8px;border:3px solid #333;background:#262d34;color:#ddd;cursor:pointer;}',
            '.t2j-btn2.t2j-on{background:#00a4dc;border-color:#00a4dc;color:#fff;}',
            '.t2j-f:focus{outline:none;border-color:#fff !important;box-shadow:0 0 0 3px #00a4dc;}',
            '.t2j-msg{padding:4px 3% 8px;min-height:36px;color:#bbb;}',
            '.t2j-msg.t2j-err{color:#ff8a80;}',
            '.t2j-list{-webkit-flex:1;flex:1;overflow-y:auto;padding:4px 3% 40px;}',
            '.t2j-row{display:block;width:100%;text-align:left;margin:0 0 10px;padding:14px 18px;border-radius:10px;border:3px solid #232a31;',
            'background:#1a2026;color:#eee;font-size:20px;cursor:pointer;font-family:inherit;}',
            '.t2j-row:focus{background:#22303b;}',
            '.t2j-name{font-size:21px;font-weight:600;word-break:break-all;}',
            '.t2j-meta{margin-top:6px;color:#aaa;font-size:17px;}',
            '.t2j-tag{display:inline-block;margin:6px 6px 0 0;padding:2px 8px;border-radius:4px;background:#333c45;color:#ddd;font-size:15px;}',
            '.t2j-tag.t2j-fl{background:#2e7d32;color:#fff;}',
            '.t2j-warn{margin-top:6px;color:#ffb74d;font-size:17px;}',
            '.t2j-act{display:none;margin-top:10px;font-size:19px;font-weight:600;color:#00a4dc;}',
            '.t2j-armed .t2j-act,.t2j-sent .t2j-act,.t2j-failed .t2j-act,.t2j-sending .t2j-act{display:block;}',
            '.t2j-armed{border-color:#00a4dc;}',
            '.t2j-sent .t2j-act{color:#81c784;}',
            '.t2j-failed .t2j-act{color:#ff8a80;}',
            '.t2j-hint{padding:0 3% 10px;color:#777;font-size:15px;}',
            '.t2j-bar{height:10px;margin-top:10px;border-radius:5px;background:#333c45;overflow:hidden;}',
            '.t2j-bar>div{height:100%;background:#00a4dc;}',
            '.t2j-bar>div.t2j-done{background:#2e7d32;}',
            '.t2j-headerbtn svg{display:block;}',
            '.t2j-modern{background:none;border:0;color:inherit;padding:12px;margin:0 2px;border-radius:50%;cursor:pointer;display:-webkit-inline-flex;display:inline-flex;}',
            '.t2j-modern:hover,.t2j-modern:focus{background:rgba(255,255,255,.1);outline:none;}',
            '.t2j-fab{position:fixed;right:20px;bottom:20px;z-index:9999;width:56px;height:56px;border-radius:50%;border:0;background:#00a4dc;color:#fff;cursor:pointer;',
            'display:-webkit-flex;display:flex;-webkit-align-items:center;align-items:center;-webkit-justify-content:center;justify-content:center;}'
        ].join('');
        var style = document.createElement('style');
        style.id = 't2j-style';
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
        var existing = document.querySelector('.t2j-headerbtn');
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
        } else if (existing || (!target && document.querySelector('.t2j-fab'))) {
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
                btn.className = 't2j-headerbtn t2j-modern';
                btn.tabIndex = 0;
            } else {
                // Same markup as Jellyfin's own header buttons (font icon, not our svg), so it is the same
                // size and lines up with them. The TV's arrow-key navigation skipped the smaller, offset svg.
                btn.setAttribute('is', 'paper-icon-button-light');
                btn.className = 't2j-headerbtn headerButton headerButtonRight paper-icon-button-light';
                btn.innerHTML = '<span class="material-icons file_download" aria-hidden="true"></span>';
            }
            target.el.insertBefore(btn, target.before || target.el.firstChild);
            var fab = document.querySelector('.t2j-fab');
            if (fab) { fab.parentNode.removeChild(fab); }
        } else if (document.body) {
            btn.className = 't2j-fab';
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
        api('GET', 'Tor2Jelly/Status', null, function (err, data) {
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
        var old = document.querySelectorAll('.t2j-headerbtn, .t2j-fab');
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
        overlay.id = 't2j-overlay';
        overlay.setAttribute('role', 'dialog');
        overlay.setAttribute('aria-label', 'Jelly Day');
        overlay.innerHTML =
            '<div class="t2j-top">' +
            '<div class="t2j-title">Jelly Day</div>' +
            '<input id="t2j-q" class="t2j-f" type="search" placeholder="Search TorrentDay" autocomplete="off" />' +
            '<button type="button" class="t2j-f t2j-btn2" data-act="search">Search</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-type="">All</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-type="movies">Movies</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-type="tv">TV</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-act="free">Freeleech only</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-act="downloads">Downloads</button>' +
            '<button type="button" class="t2j-f t2j-btn2" data-act="close">Close</button>' +
            '</div>' +
            '<div class="t2j-msg" aria-live="polite"></div>' +
            '<div class="t2j-hint"></div>' +
            '<div class="t2j-list"></div>';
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
        focusEl(state.results.length ? overlay.querySelector('.t2j-row') : q());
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

    function q() { return overlay.querySelector('#t2j-q'); }

    function message(text, isError) {
        var el = overlay && overlay.querySelector('.t2j-msg');
        if (!el) { return; }
        el.textContent = text || '';
        el.className = 't2j-msg' + (isError ? ' t2j-err' : '');
    }

    function syncToggles() {
        var types = overlay.querySelectorAll('[data-type]');
        for (var i = 0; i < types.length; i++) {
            (types[i].getAttribute('data-type') === state.type ? addClass : removeClass)(types[i], 't2j-on');
        }
        var dl = overlay.querySelector('[data-act="downloads"]');
        (state.view === 'downloads' ? addClass : removeClass)(dl, 't2j-on');
        overlay.querySelector('.t2j-hint').textContent = state.view === 'downloads' ? DL_HINT : SEARCH_HINT;
        var free = overlay.querySelector('[data-act="free"]');
        (state.free ? addClass : removeClass)(free, 't2j-on');
        free.setAttribute('aria-pressed', state.free ? 'true' : 'false');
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
        var url = 'Tor2Jelly/Search?q=' + encodeURIComponent(state.q) + (state.free ? '&free=true' : '') + (state.type ? '&type=' + state.type : '');
        api('GET', url, null, function (err, data) {
            state.busy = false;
            if (!overlay) { return; }
            if (err) {
                message(err, true);
                return;
            }
            state.results = (data && data.results) || [];
            message(state.results.length ? state.results.length + ' results, best first.' : 'No matches.');
            renderResults();
            var first = overlay.querySelector('.t2j-row');
            if (first) { focusEl(first); }
        });
    }

    function renderResults() {
        var list = overlay.querySelector('.t2j-list');
        var html = '';
        for (var i = 0; i < state.results.length; i++) {
            var r = state.results[i];
            var tags = '';
            for (var t = 0; t < (r.tags || []).length; t++) {
                tags += '<span class="t2j-tag' + (r.tags[t] === 'FREELEECH' ? ' t2j-fl' : '') + '">' + esc(r.tags[t]) + '</span>';
            }
            html += '<button type="button" class="t2j-f t2j-row" data-i="' + i + '">' +
                '<div class="t2j-name">' + esc(r.name) + '</div>' +
                '<div class="t2j-meta">' + esc(r.category) + ' · ' + humanSize(r.size) + ' · ' + r.seeders + ' seeders, ' +
                r.leechers + ' leechers · ' + age(r.added) + '</div>' +
                (tags ? '<div>' + tags + '</div>' : '') +
                (r.warning ? '<div class="t2j-warn">⚠ ' + esc(r.warning) + '</div>' : '') +
                '<div class="t2j-act"></div>' +
                '</button>';
        }
        list.innerHTML = html;
        list.scrollTop = 0;
    }

    function rowAction(row) {
        var i = parseInt(row.getAttribute('data-i'), 10);
        var r = state.results[i];
        if (!r || row.className.indexOf('t2j-sending') >= 0 || row.className.indexOf('t2j-sent') >= 0) {
            return;
        }
        if (state.armed !== row) {
            disarm();
            state.armed = row;
            removeClass(row, 't2j-failed');
            addClass(row, 't2j-armed');
            row.querySelector('.t2j-act').textContent = 'Press OK again to send this to the seedbox.';
            return;
        }
        state.armed = null;
        removeClass(row, 't2j-armed');
        addClass(row, 't2j-sending');
        row.querySelector('.t2j-act').textContent = 'Sending…';
        api('POST', 'Tor2Jelly/Grab', { Id: r.id }, function (err, data) {
            removeClass(row, 't2j-sending');
            var act = row.querySelector('.t2j-act');
            if (err) {
                addClass(row, 't2j-failed');
                act.textContent = 'Failed: ' + err;
            } else {
                addClass(row, 't2j-sent');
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
        overlay.querySelector('.t2j-list').innerHTML = '';
        message('Loading downloads\u2026');
        loadDownloads();
        stopTimer();
        dlTimer = setInterval(loadDownloads, 5000);
    }

    function loadDownloads() {
        api('GET', 'Tor2Jelly/Downloads', null, function (err, data) {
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
        var box = overlay.querySelector('.t2j-list');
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
            html += '<button type="button" class="t2j-f t2j-row t2j-dl" data-d="' + i + '">' +
                '<div class="t2j-name">' + esc(d.name) + '</div>' +
                '<div class="t2j-meta">' + bits.join(' \u00b7 ') + '</div>' +
                '<div class="t2j-bar"><div class="' + (d.progress >= 1 ? 't2j-done' : '') + '" style="width:' + pct + '%"></div></div>' +
                (d.message ? '<div class="t2j-warn">' + esc(d.message) + '</div>' : '') +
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
            removeClass(state.armed, 't2j-armed');
            var act = state.armed.querySelector('.t2j-act');
            if (act) { act.textContent = ''; }
            state.armed = null;
        }
    }

    function activate(el) {
        if (!el) { return; }
        if (el.id === 't2j-q') {
            search();
            return;
        }
        var act = el.getAttribute('data-act');
        if (act === 'search') { search(); return; }
        if (act === 'downloads') { showDownloads(); return; }
        if (act === 'close') { close(); return; }
        if (act === 'free') { state.free = !state.free; backToSearch(); return; }
        if (el.hasAttribute('data-type')) { state.type = el.getAttribute('data-type'); backToSearch(); return; }
        if (el.hasAttribute('data-i')) { rowAction(el); }
    }

    function onClick(e) {
        var el = e.target;
        while (el && el !== overlay && !(el.className && String(el.className).indexOf('t2j-f') >= 0)) {
            el = el.parentNode;
        }
        if (el && el !== overlay && el.id !== 't2j-q') {
            e.preventDefault();
            activate(el);
        }
    }

    // ---------- remote / keyboard navigation ----------

    function focusEl(el) {
        if (!el) { return; }
        if (state.armed && state.armed !== el) { disarm(); }
        try { el.focus(); } catch (e) { /* ignore */ }
        var list = overlay.querySelector('.t2j-list');
        if (list.contains(el)) {
            var lr = list.getBoundingClientRect();
            var er = el.getBoundingClientRect();
            if (er.bottom > lr.bottom - 20) {
                list.scrollTop += er.bottom - lr.bottom + 40;
            } else if (er.top < lr.top + 10) {
                list.scrollTop -= lr.top - er.top + 20;
            }
        }
    }

    function move(dir) {
        var items = overlay.querySelectorAll('.t2j-f');
        var cur = document.activeElement;
        if (!cur || !overlay.contains(cur)) {
            focusEl(items[0]);
            return;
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
            (k === KEY.BACKSPACE && document.activeElement && document.activeElement.id !== 't2j-q');
    }

    function onKey(e) {
        if (!overlay) {
            return;
        }
        // While the screen is open, Jellyfin must not react to keys behind it.
        e.stopPropagation();
        var k = e.keyCode || e.which;
        var inInput = document.activeElement && document.activeElement.id === 't2j-q';
        if (isBack(e)) {
            e.preventDefault();
            if (state.armed) { disarm(); } else { close(); }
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

    // ---------- start ----------

    window.addEventListener('keydown', onKey, true);
    window.addEventListener('keyup', swallow, true);
    window.addEventListener('keypress', swallow, true);
    window.addEventListener('popstate', function () { if (overlay && !standalone) { close(); } }, false);

    window.Tor2Jelly = { open: open, close: close };

    if (standalone) {
        var start = function () {
            open();
            if (!getToken()) {
                message('Sign in to Jellyfin in this browser first, then come back to this page.', true);
            } else {
                api('GET', 'Tor2Jelly/Status', null, function (err, data) {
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
            diagEl.id = 't2j-diag';
            diagEl.style.cssText = 'position:fixed;left:8px;bottom:8px;z-index:100000;margin:0;padding:8px 10px;max-width:70%;' +
                'background:rgba(0,0,0,.85);color:#9f9;font:14px/1.35 monospace;white-space:pre-wrap;pointer-events:none;border-radius:6px;';
            document.body.appendChild(diagEl);
        }
        var btn = document.querySelector('.t2j-headerbtn');
        var search = document.querySelector('.headerSearchButton');
        var user = document.querySelector('.headerUserButton');
        var lines = [
            'Jelly Day diag  server ' + status.version + '  script ' + SCRIPT_BUILD,
            'UA: ' + navigator.userAgent,
            'html: ' + document.documentElement.className + '  font ' + getComputedStyle(document.documentElement).fontSize +
                '  view ' + window.innerWidth + 'x' + window.innerHeight,
            'button: ' + (btn ? describe(btn) + '  ' + rectOf(btn) + '  inner ' + btn.innerHTML.slice(0, 50) : 'none') +
                (document.querySelector('.t2j-fab') ? '  (fab)' : ''),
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
        updateDiagnostics();
    }, 1500);
    refreshStatus();
})();

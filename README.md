# Jelly Day

A Jellyfin plugin, formerly called Tor2Jelly.

Search TorrentDay from inside Jellyfin and send a release to rtorrent on your seedbox.

- **Admins** set the TorrentDay cookie, seedbox login and folders once, on the plugin's settings page
  (Dashboard → Plugins → Jelly Day). Jellyfin only lets admins read plugin settings, so regular users never
  see the cookie or password.
- **Every signed-in user** (or only the users you list) gets a download-arrow button in Jellyfin's top bar.
  It opens a full-screen search: type, pick a result, press OK/click twice, and it's sent to rtorrent, labelled
  `tor2jelly`, into `Shows/<Series Name>/` or `Movies/<Movie Name (Year)>/`.
- A **Downloads** tab on the same screen shows what's been sent: progress, speed, time left, status
  (downloading, paused, seeding...) and who sent it, refreshed every few seconds.
- The search screen works with a TV remote: arrows move, OK selects, Back closes. The LG webOS app loads
  Jellyfin's web interface from your server, so the button shows up there too.

Results are ranked by seeders, preferred resolution (2160p > 1080p > 720p), source (REMUX/BluRay/WEB-DL),
HDR/DV/Atmos/x265 extras and freeleech; CAM/TS copies sink with a warning and dead torrents are hidden.

## Install from Jellyfin's plugin catalog (Jellyfin 12)

1. Dashboard → **Plugins** → **Repositories** (the gear or "Manage repositories") → **+**, and add:
   - Name: `Jelly Day`
   - URL: `https://raw.githubusercontent.com/keenedge/jelly-day/main/manifest.json`
2. Dashboard → Plugins → **Catalog** → **Jelly Day** (under General) → **Install**, then restart Jellyfin.
3. Dashboard → Plugins → **Jelly Day**: paste the TorrentDay cookie, the rtorrent XML-RPC address
   (`https://SERVER.whatbox.ca/xmlrpc`), username and password, check the folders, **Save**, then
   **Test the rtorrent connection**.

New versions then show up in Jellyfin like any other plugin update (Dashboard → Plugins shows "update
available", or they install themselves if automatic plugin updates are on). Settings carry over between
versions. If you installed an older zip by hand, the catalog version replaces it.

### Jellyfin 10.11, or installing by hand

Download `tor2jelly_<version>_jellyfin-12.zip` or `..._jellyfin-10.11.zip` from
[Releases](../../releases), unzip it into a new folder `plugins/Jelly Day_<version>/` in Jellyfin's data folder
(Docker: `/config/plugins`, Linux packages: `/var/lib/jellyfin/plugins`, Whatbox: `~/.config/jellyfin/data/plugins`),
delete any older `Tor2Jelly_*` or `Jelly Day_*` folder, and restart Jellyfin. The catalog only lists the Jellyfin 12 build,
because Jellyfin 12 would otherwise also offer the 10.11 build.

## Publishing a new version

1. Merge the change to `main`.
2. Actions → **Release** → **Run workflow**, enter a version (four numbers, higher than the last, e.g. `1.0.2.0`)
   and a one-line changelog.

The workflow runs the tests, builds both zips, publishes a GitHub release with them, and adds the version
(with its MD5 checksum) to `manifest.json` on `main`. Jellyfin picks it up the next time it checks the catalog.

## If the button doesn't show

Users can open `https://your-jellyfin/Tor2Jelly/Page` after signing in. The plugin adds its script to
jellyfin-web's `index.html` as it's served (nothing on disk changes); a reverse proxy that rewrites pages can
get in the way. Installing the optional File Transformation plugin gives it a second route.

## How it works

- `GET /Tor2Jelly/Search?q=&type=movies|tv&free=true` and `POST /Tor2Jelly/Grab {"Id": n}` are Jellyfin API
  endpoints that need a signed-in user. Grab only accepts ids from a recent search; the folder name comes from
  TorrentDay's release name on the server, not from the browser.
- Sending loads the torrent paused, creates nested folders (`mkdir -p` via rtorrent, best effort), then starts
  it explicitly by info hash, because some rtorrent setups leave `load.raw_start` torrents paused.
- `GET /Tor2Jelly/Downloads` lists rtorrent's torrents with the plugin's label (one `d.multicall2` call).
  The sender's Jellyfin username is stored on the torrent as `d.custom=t2j_user`.
- `GET /Tor2Jelly/Health` (admins only) checks the rtorrent connection.
- The browser script is plain ES5 so it runs on older TVs, and calls the API with the user's own token.

## Build and test

Needs the .NET 10 SDK.

```bash
dotnet test src/Jellyfin.Plugin.Tor2Jelly.Tests
./build.sh            # dist/tor2jelly_<version>_jellyfin-12.zip and -10.11.zip
```

`-p:JellyfinTarget=10.11` builds for Jellyfin 10.11 (.NET 9); the default is Jellyfin 12 (.NET 10).

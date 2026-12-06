#!/usr/bin/env bash
# Builds the plugin zips into dist/.
#   ./build.sh              version from Directory.Build.props
#   ./build.sh 1.2.0.0      explicit version (what the release workflow does)
# Each zip holds the plugin dll and meta.json at the top level: Jellyfin's catalog installs it into
# plugins/Jelly Day_<version>/, and for a manual install you unzip it into that folder yourself.
set -euo pipefail
cd "$(dirname "$0")"
VERSION=${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)}
GUID=$(sed -n 's/.*PluginGuid = "\(.*\)".*/\1/p' src/Jellyfin.Plugin.Tor2Jelly/Plugin.cs)
rm -rf dist && mkdir -p dist

for target in 12 10.11; do
  case $target in
    12) abi=12.0.0.0 ;;
    10.11) abi=10.11.0.0 ;;
  esac
  out=dist/build-$target
  dotnet publish src/Jellyfin.Plugin.Tor2Jelly -c Release -p:JellyfinTarget=$target \
    -p:Version=$VERSION -p:AssemblyVersion=$VERSION -p:FileVersion=$VERSION -o "$out" --nologo -v quiet
  find "$out" -type f ! -name 'Jellyfin.Plugin.Tor2Jelly.dll' -delete
  cp images/jelly-day.png "$out/"
  cat > "$out/meta.json" <<JSON
{
  "category": "General",
  "changelog": "",
  "description": "Search TorrentDay and send releases to rtorrent on your seedbox. Admins keep the cookie and password on the server; any signed-in user can search and send.",
  "guid": "$GUID",
  "name": "Jelly Day",
  "overview": "Search TorrentDay and send to rtorrent",
  "owner": "keenedge",
  "targetAbi": "$abi",
  "timestamp": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "version": "$VERSION",
  "imagePath": "jelly-day.png",
  "status": "Active",
  "autoUpdate": true,
  "assemblies": ["Jellyfin.Plugin.Tor2Jelly.dll"]
}
JSON
  (cd "$out" && zip -qX "../tor2jelly_${VERSION}_jellyfin-${target}.zip" Jellyfin.Plugin.Tor2Jelly.dll meta.json jelly-day.png)
  echo "dist/tor2jelly_${VERSION}_jellyfin-${target}.zip"
done

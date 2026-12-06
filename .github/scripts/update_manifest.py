"""Adds (or replaces) one version in the Jellyfin plugin repository manifest.

usage: update_manifest.py MANIFEST VERSION TARGET_ABI SOURCE_URL ZIP CHANGELOG
"""
import datetime
import hashlib
import json
import sys
from pathlib import Path

PACKAGE = {
    "guid": "6f2b6f43-5c2e-4f0b-9d0a-7a8e2a1f4c11",
    "name": "Jelly Day",
    "overview": "Search TorrentDay and send to rtorrent",
    "description": "Search TorrentDay from inside Jellyfin and send a release to rtorrent on your seedbox. "
                   "Admins keep the TorrentDay cookie and seedbox password on the server; any signed-in user "
                   "gets a search button, including in the LG TV app.",
    "owner": "keenedge",
    "category": "General",
    "imageUrl": "https://raw.githubusercontent.com/keenedge/jelly-day/main/images/jelly-day.png",
}


def main(manifest: str, version: str, abi: str, url: str, zip_path: str, changelog: str) -> None:
    path = Path(manifest)
    data = json.loads(path.read_text()) if path.exists() and path.read_text().strip() else []
    pkg = next((p for p in data if p.get("guid") == PACKAGE["guid"]), None)
    if pkg is None:
        pkg = {**PACKAGE, "versions": []}
        data.append(pkg)
    pkg.update(PACKAGE)
    entry = {
        "version": version,
        "changelog": changelog,
        "targetAbi": abi,
        "sourceUrl": url,
        "checksum": hashlib.md5(Path(zip_path).read_bytes()).hexdigest(),
        "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }
    pkg["versions"] = [entry] + [v for v in pkg.get("versions", []) if v.get("version") != version]
    pkg["versions"].sort(key=lambda v: tuple(int(x) for x in v["version"].split(".")), reverse=True)
    path.write_text(json.dumps(data, indent=2) + "\n")


if __name__ == "__main__":
    main(*sys.argv[1:7])

"""KwickWrapped - swap each top show's picture for the show's own poster.

Tracearr only knows the picture of the EPISODE that was played (a wide still).
A "Top Shows" list wants the show's poster, so this asks Jellyfin which show each
of those episodes belongs to. Read-only, a handful of requests, answers kept in
cache/series.json so the next run asks only about new shows.

It also stamps each account with its Jellyfin user id (add_ids), so the plugin still
finds a member after they are renamed.

Both need jellyfin_url and jellyfin_key in config.json (an API key from Jellyfin's
Dashboard > API Keys; never printed). Without them, or if Jellyfin cannot be reached,
nothing breaks: the episode stills are left in and accounts are matched by name.
"""

import json
import re
import urllib.parse
import urllib.request
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CACHE = ROOT / "cache" / "series.json"
ITEM = re.compile(r"^/Items/([0-9a-fA-F]{32})/Images/Primary")


def _login():
    """(address, key) for Jellyfin from config.json, or None when they are not set."""
    config = kww_config.load()
    if config.get("jellyfin_url") and config.get("jellyfin_key"):
        return config["jellyfin_url"], config["jellyfin_key"]
    return None


def _ask(base, key, ids):
    url = base.rstrip("/") + "/Items?" + urllib.parse.urlencode({"ids": ",".join(ids), "enableImages": "false"})
    req = urllib.request.Request(url, headers={
        "Authorization": f'MediaBrowser Client="KwickWrapped", Device="KwickWrapped tool", DeviceId="kwickwrapped-builder", '
                         f'Version="1.0.0", Token="{key}"',
        "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.loads(r.read()).get("Items", [])


def add_ids(data):
    """Stamp each account with its Jellyfin user id, so the plugin (and a companion site) can
    match a member exactly even after a rename. Returns a short report line (counts only)."""
    login = _login()
    if not login:
        return "ids: jellyfin_url / jellyfin_key are not set in config.json, accounts are matched by name only"
    base, key = login
    try:
        req = urllib.request.Request(base.rstrip("/") + "/Users", headers={
            "Authorization": f'MediaBrowser Client="KwickWrapped", Device="KwickWrapped tool", DeviceId="kwickwrapped-builder", '
                             f'Version="1.0.0", Token="{key}"',
            "Accept": "application/json"})
        with urllib.request.urlopen(req, timeout=60) as r:
            people = json.loads(r.read())
    except Exception as ex:                                      # noqa: BLE001
        return f"ids: Jellyfin user list not read ({type(ex).__name__}: {ex}), accounts are matched by name only"
    by_name = {(p.get("Name") or "").lower(): (p.get("Id") or "").replace("-", "").lower() for p in people}
    hit = 0
    for name, rec in data["users"].items():
        if by_name.get(name):
            rec["uid"] = by_name[name]
            hit += 1
    return f"ids: Jellyfin has {len(people)} accounts; {hit} of the {len(data['users'])} accounts with plays were matched to one"


def fix(data):
    """Rewrite top-show pictures in `data` (what compute.build returns). Returns a short report line."""
    spots = []
    for rec in data["users"].values():
        spots += rec.get("top_shows") or []
    spots += data["community"].get("top_shows") or []
    wanted = {}
    for s in spots:
        m = ITEM.match(s.get("img") or "")
        if m:
            wanted.setdefault(m.group(1).lower(), []).append(s)
    if not wanted:
        return "posters: nothing to look up"

    try:
        known = json.loads(CACHE.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        known = {}
    todo = [i for i in wanted if i not in known]
    asked = 0
    if todo:
        login = _login()
        if not login:
            return "posters: jellyfin_url / jellyfin_key are not set in config.json, episode stills left in"
        base, key = login
        try:
            for n in range(0, len(todo), 80):
                chunk = todo[n:n + 80]
                got = {i["Id"].lower(): i for i in _ask(base, key, chunk)}
                for ep in chunk:
                    item = got.get(ep)
                    # an episode points at its show; anything else (or a deleted item) keeps its own picture
                    known[ep] = (item or {}).get("SeriesId", "").lower() or ""
                asked += len(chunk)
        except Exception as ex:                                  # noqa: BLE001
            CACHE.write_text(json.dumps(known), encoding="utf-8")
            return f"posters: Jellyfin lookup stopped ({type(ex).__name__}: {ex}); {asked} looked up, the rest keep episode stills"
        CACHE.write_text(json.dumps(known), encoding="utf-8")

    swapped = 0
    for ep, items in wanted.items():
        series = known.get(ep)
        if series:
            for s in items:
                s["img"] = f"/Items/{series}/Images/Primary"
                swapped += 1
    return f"posters: {len(wanted)} shows, {asked} asked from Jellyfin just now, {swapped} pictures switched to the show poster"

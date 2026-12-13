"""KwickWrapped - the tool's settings.

Everything the scripts need to know about YOUR servers lives in one file, config.json, in the
folder above this one. Copy config.example.json to config.json and fill it in. config.json is
never committed (it holds your keys).

    tracearr_url, tracearr_key   where your Tracearr is, and an API key for it (read-only use)
    tracearr_server              the name Tracearr gives your Jellyfin server; leave empty if
                                 Tracearr only watches one server
    jellyfin_url, jellyfin_key   where your Jellyfin is, and an API key (Dashboard > API Keys).
                                 Optional: used for show posters, for matching accounts by id,
                                 and by send.py to upload for you
    timezone                     the time zone the year is counted in, such as America/Chicago
    brand, site                  the name on the cards ("Your 2026 On ...") and the address
                                 printed on the picture members save. Both optional
    discord, telegram, forum     your community links for the Share panel. Optional
    share_page                   the address the TV video sends people to for the full cards.
                                 Empty = your Jellyfin address + /KwickWrapped/Web/

The numbers further down config.example.json (min_hours and so on) decide who gets a full
Wrapped; the defaults are sensible.

If you would rather not keep keys in config.json, put a file named private_hooks.py beside this
one with a function  fill(config)  that sets them from wherever you do keep them. It is never
committed either.
"""

import datetime as dt
import json
import os
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
# Another settings file can be named in the KWW_CONFIG environment variable (a second server, a test).
CONFIG = Path(os.environ["KWW_CONFIG"]) if os.environ.get("KWW_CONFIG") else ROOT / "config.json"
EXAMPLE = ROOT / "config.example.json"

DEFAULTS = {
    "tracearr_url": "",
    "tracearr_key": "",
    "tracearr_server": "",
    "jellyfin_url": "",
    "jellyfin_key": "",
    "timezone": "America/Chicago",
    "brand": "",
    "site": "",
    "discord": "",
    "telegram": "",
    "forum": "",
    "share_page": "",
    "min_play_seconds": 120,      # shorter than this is "started the wrong thing" and is dropped
    "min_hours": 5,               # an account under this gets the short "not much this year" card
    "min_plays": 10,
    "top_shows": 5,
    "top_movies": 5,
    "fan_minutes": 30,            # watched at least this much of a show to count as one of its fans
    "exclude_titles": [],         # titles (show or movie) left out of everyone's Wrapped, any case
    "device_names": {},           # your own apps: {"word in what Tracearr calls the app": "Name Members See"}
    "plugin_repo_url": "",        # only for people who build and host the plugin themselves
    "github_repo": "",            # the same, hosted on GitHub: "owner/name"
    "extra_card_folders": [],     # more folders stage.py copies the cards into (your own site, say)
}

UTC = dt.timezone.utc


def load():
    """config.json laid over the defaults, then private_hooks.fill() if there is one."""
    config = dict(DEFAULTS)
    if CONFIG.exists():
        try:
            config.update(json.loads(CONFIG.read_text(encoding="utf-8-sig")))
        except ValueError as ex:
            raise SystemExit(f"config.json could not be read ({ex}). It has to be valid JSON: check for a missing comma or quote.")
    private_hooks = None
    if not os.environ.get("KWW_CONFIG"):                         # a named settings file stands on its own
        try:
            import private_hooks
        except ImportError:
            pass
    if private_hooks is not None and hasattr(private_hooks, "fill"):
        private_hooks.fill(config)
    for key in ("tracearr_url", "jellyfin_url"):
        config[key] = str(config.get(key) or "").strip().rstrip("/")
    return config


def need(config, *keys, why=""):
    """Stop with a plain message when a setting the script cannot do without is empty."""
    missing = [k for k in keys if not str(config.get(k) or "").strip()]
    if missing:
        where = "config.json" if CONFIG.exists() else "config.json (copy config.example.json to config.json first)"
        raise SystemExit(f"Set {', '.join(missing)} in {where}" + (f": {why}" if why else "."))


def host(config):
    """What the data file carries about the service itself (only the ones that are filled in)."""
    return {k: str(config[k]).strip() for k in ("brand", "site", "discord", "telegram", "forum") if str(config.get(k) or "").strip()}


def share_page(config):
    """Where the TV video sends people for the full cards, or "" when there is nowhere to send them."""
    page = str(config.get("share_page") or "").strip()
    if page:
        return page
    return config["jellyfin_url"] + "/KwickWrapped/Web/" if config.get("jellyfin_url") else ""


# ---------------------------------------------------------------- time zones

# Python on Windows has no time-zone table of its own (that is the tzdata package). So the
# common United States zones are worked out here, and any other zone needs:  pip install tzdata
_US = {"America/New_York": -5, "America/Detroit": -5, "America/Chicago": -6, "America/Denver": -7,
       "America/Boise": -7, "America/Los_Angeles": -8, "America/Anchorage": -9}
_FIXED = {"UTC": 0, "Etc/UTC": 0, "America/Phoenix": -7, "Pacific/Honolulu": -10}


def _nth_sunday(year, month, n):
    d = dt.date(year, month, 1)
    return d + dt.timedelta(days=(6 - d.weekday()) % 7 + 7 * (n - 1))


def offset_hours(zone):
    """A function: a UTC moment -> how many hours that zone was from UTC at that moment."""
    try:
        from zoneinfo import ZoneInfo
        tz = ZoneInfo(zone)
        return lambda t: t.astimezone(tz).utcoffset().total_seconds() / 3600
    except Exception:                                            # noqa: BLE001 - no table on this PC
        pass
    if zone in _FIXED:
        fixed = _FIXED[zone]
        return lambda t: fixed
    if zone in _US:
        std = _US[zone]

        def us(t):
            # daylight time: 2am on the second Sunday of March to 2am on the first Sunday of November
            start = dt.datetime.combine(_nth_sunday(t.year, 3, 2), dt.time(2), tzinfo=UTC) - dt.timedelta(hours=std)
            end = dt.datetime.combine(_nth_sunday(t.year, 11, 1), dt.time(2), tzinfo=UTC) - dt.timedelta(hours=std + 1)
            return std + 1 if start <= t < end else std
        return us
    raise SystemExit(f"This computer has no time-zone table for '{zone}'. Run:  pip install tzdata   and try again.")


def zone_words(zone):
    """How the zone is named on a card: "Central time" for the common US ones, else the place."""
    names = {"America/New_York": "Eastern time", "America/Detroit": "Eastern time", "America/Chicago": "Central time",
             "America/Denver": "Mountain time", "America/Boise": "Mountain time", "America/Phoenix": "Arizona time",
             "America/Los_Angeles": "Pacific time", "America/Anchorage": "Alaska time", "Pacific/Honolulu": "Hawaii time",
             "UTC": "UTC", "Etc/UTC": "UTC"}
    return names.get(zone) or zone.split("/")[-1].replace("_", " ") + " time"


if __name__ == "__main__":
    c = load()
    print("config.json:", "found" if CONFIG.exists() else "NOT FOUND (copy config.example.json to config.json)")
    for k in DEFAULTS:
        v = c.get(k)
        shown = ("set" if v else "empty") if k.endswith("_key") else v
        print(f"  {k}: {shown}")
    sys.exit(0)

"""KwickWrapped - send this year's data file (and the TV videos) to the Jellyfin plugin.

This CHANGES what members see on your live Jellyfin server, so run it on purpose. Everything
it does can also be done by hand on the plugin's page in Jellyfin's dashboard.

It signs in with jellyfin_url and jellyfin_key from config.json (an API key from Jellyfin's
Dashboard > API Keys; never printed).

    python send.py --status   # only ask the plugin what it has loaded (changes nothing)
    python send.py            # send this year's data file
    python send.py 2026
    python send.py 2026 --tv  # send the TV videos in out/tv/2026/ that the server does not have yet
"""

import datetime as dt
import json
import re
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
PIECE = 512 * 1024                                # small enough for any proxy in front of Jellyfin
GOOD_NAME = re.compile(r"^(?:[0-9a-f]{32}\.mp4|everyone\.mp4|poster\.jpg|backdrop\.jpg)$")   # what the plugin takes


def call(base, key, path, data=None, kind="application/json", timeout=120):
    req = urllib.request.Request(base + path, data=data, method="POST" if data is not None else "GET", headers={
        "Authorization": f'MediaBrowser Client="KwickWrapped", Device="KwickWrapped tool", DeviceId="kwickwrapped-builder", '
                         f'Version="1.0.0", Token="{key}"',
        "Content-Type": kind, "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        body = r.read()
        return json.loads(body) if body else {}


def show(s):
    if not s.get("loaded"):
        print("The plugin has nothing loaded.")
    else:
        print(f"The plugin has {s['year']} loaded: {s['accounts']} accounts, {s['fullWrapped']} with a full Wrapped, "
              f"through {s.get('through')}, uploaded {s.get('uploaded')}.")


def show_tv(s):
    words = {"off": "switched off", "waiting": "switched on, waiting for the videos", "showing": "showing on TVs",
             "starting": "starting", "nameTaken": "NOT showing: another library already has that name",
             "error": "NOT showing: something went wrong (see Jellyfin's log)"}
    print(f"TV recap: {words.get(s.get('state'), s.get('state'))}. The server has videos for {s.get('with', 0)} accounts"
          + (", the one for everybody else" if s.get("everyone") else ", NOT the one for everybody else")
          + (" and the picture." if s.get("poster") else " and NO picture."))


def patient(base, key, path, data, tries=5):
    """call(), but a dropped connection is tried again a few times before giving up. A piece
    that did arrive the first time makes the plugin answer "restart", which send_file handles."""
    for attempt in range(1, tries + 1):
        try:
            return call(base, key, path, data=data, kind="application/octet-stream", timeout=300)
        except urllib.error.HTTPError:
            raise                                                # an answer, not a dropped connection
        except (urllib.error.URLError, OSError):
            if attempt == tries:
                raise
            time.sleep(2 * attempt)


def send_file(base, key, year, path):
    """One file, in pieces. Returns "done", or the reason it was refused."""
    size = path.stat().st_size
    for _ in range(3):
        at = 0
        state = {}
        with open(path, "rb") as f:
            while at < size:
                piece = f.read(PIECE)
                try:
                    state = patient(base, key, f"/KwickWrapped/Tv/Part?year={year}&name={path.name}&at={at}&size={size}", piece)
                except urllib.error.HTTPError as ex:
                    if ex.code != 400:
                        raise
                    try:                                         # the plugin says why in plain words
                        return json.loads(ex.read()).get("message") or "refused"
                    except ValueError:
                        return "refused"
                if state.get("state") == "restart":
                    break
                at += len(piece)
        if state.get("state") == "done":
            return "done"
    return "the server kept asking to start again"


def send_tv(base, key, year):
    folder = ROOT / "out" / "tv" / str(year)
    files = sorted(p for p in folder.glob("*") if GOOD_NAME.match(p.name)) if folder.is_dir() else []
    if not files:
        print(f"There are no videos in out/tv/{year}/ yet. Run make_videos.py first.")
        return 1
    status = call(base, key, "/KwickWrapped/Tv/Status")
    if not status.get("loaded") or status.get("year") != year:
        print(f"The plugin does not have the {year} data file loaded. Send that first:  python send.py {year}")
        return 1
    have = status.get("files") or {}
    todo = [p for p in files if have.get(p.name) != p.stat().st_size]
    total = sum(p.stat().st_size for p in todo)
    print(f"{len(files)} files in out/tv/{year}/; the server already has {len(files) - len(todo)}; "
          f"sending {len(todo)} ({total / 1048576:.0f} MB).")
    sent = failed = 0
    for n, p in enumerate(todo, 1):
        try:
            result = send_file(base, key, year, p)
        except urllib.error.HTTPError:
            raise
        except (urllib.error.URLError, OSError) as ex:
            result = type(ex).__name__
        if result == "done":
            sent += 1
        else:
            failed += 1
            print(f"  file {n} of {len(todo)} was not taken: {result}")
        if n % 10 == 0 or n == len(todo):
            print(f"  {n} of {len(todo)} done")
    if sent:
        show_tv(call(base, key, "/KwickWrapped/Tv/Apply", data=b""))
    print(f"Sent {sent}, not taken {failed}." + (" Run it again to retry the ones that failed." if failed else ""))
    return 1 if failed else 0


def main(argv):
    config = kww_config.load()
    kww_config.need(config, "jellyfin_url", "jellyfin_key", why="send.py uploads to your Jellyfin.")
    base, key = config["jellyfin_url"], config["jellyfin_key"]
    try:
        if "--status" in argv:
            show(call(base, key, "/KwickWrapped/Status"))
            show_tv(call(base, key, "/KwickWrapped/Tv/Status"))
            return 0
        nums = [a for a in argv if a.isdigit()]
        year = int(nums[0]) if nums else dt.date.today().year
        if "--tv" in argv:
            return send_tv(base, key, year)
        path = ROOT / "out" / f"kwickwrapped-{year}-jellyfin.json"
        if not path.exists():
            print(f"{path.name} is not there. Run compute.py first.")
            return 1
        print(f"Sending {path.name} ({path.stat().st_size / 1024:.0f} KB) to {base} ...")
        show(call(base, key, "/KwickWrapped/Data", data=path.read_bytes()))
        return 0
    except urllib.error.HTTPError as ex:
        body = ex.read().decode("utf-8", "replace")[:300]
        if ex.code == 404:
            print("Jellyfin answered 404: the KwickWrapped plugin is not installed, is older than 1.1 "
                  "(for --tv and --status), or Jellyfin was not restarted after installing it.")
        elif ex.code in (401, 403):
            print(f"Jellyfin refused the key (HTTP {ex.code}). It has to be an API key made in Dashboard > API Keys.")
        else:
            print(f"Jellyfin refused it (HTTP {ex.code}). {body}")
        return 1
    except Exception as ex:                                      # noqa: BLE001
        print(f"Could not reach Jellyfin: {type(ex).__name__}: {ex}")
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

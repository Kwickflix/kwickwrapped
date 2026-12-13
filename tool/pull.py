"""KwickWrapped - step 1: copy the year's plays out of Tracearr.

Read-only: only GETs against Tracearr's public API (its /health and /history). Where
your Tracearr is, and the key for it, come from config.json (see kww_config.py):

    "tracearr_url": "https://tracearr.example.com",
    "tracearr_key": "the API key from Tracearr's Settings page"

    python pull.py            # this year
    python pull.py 2026       # a named year
    python pull.py 2026 --force   # pull every month again

What it writes (all inside cache/, which is PRIVATE - it holds what each member
watched and must never be uploaded, shared or put in git):

    plays-2026-01.jsonl.gz    one line per play, trimmed to the fields Wrapped needs
    state.json                which months are finished

A month that is over is pulled once and kept. The month we are in is pulled again
on every run. Run it as often as you like.
"""

import calendar
import concurrent.futures as cf
import datetime as dt
import gzip
import json
import os
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CACHE = ROOT / "cache"
STATE = CACHE / "state.json"
PAGE = 100                                           # Tracearr refuses anything bigger
WORKERS = 3                                          # months pulled side by side
TRIES = 5

KEEP = ("id", "serverName", "mediaType", "mediaTitle", "showTitle", "seasonNumber",
        "episodeNumber", "year", "artistName", "albumName", "startedAt", "stoppedAt",
        "durationMs", "totalDurationMs", "progressMs", "watched", "platform", "product",
        "player", "device", "thumbPath", "isTranscode", "resolution")

_print = threading.Lock()
_state = threading.Lock()


def say(*a):
    with _print:
        print(*a, flush=True)


def load_conf():
    conf = kww_config.load()
    kww_config.need(conf, "tracearr_url", "tracearr_key", why="pull.py reads the year's plays from your Tracearr.")
    return conf


def get(conf, path, timeout=120, **q):
    url = conf["tracearr_url"] + "/api/v1/public" + path
    if q:
        url += "?" + urllib.parse.urlencode(q)
    req = urllib.request.Request(url, headers={"Authorization": "Bearer " + conf["tracearr_key"]})
    last = None
    for attempt in range(TRIES):
        try:
            with urllib.request.urlopen(req, timeout=timeout) as r:
                return json.loads(r.read())
        except urllib.error.HTTPError as ex:
            last = ex
            if ex.code in (400, 401, 403, 404):
                raise
        except Exception as ex:                              # noqa: BLE001
            last = ex
        time.sleep(3 * (2 ** attempt))
    raise last


def trim(row):
    out = {k: row.get(k) for k in KEEP if row.get(k) not in (None, "")}
    u = row.get("user") or {}
    out["userId"] = u.get("id")
    out["username"] = u.get("username")
    return out


def read_state():
    try:
        return json.loads(STATE.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def write_state(key, value):
    with _state:
        s = read_state()
        s[key] = value
        tmp = STATE.with_suffix(".tmp")
        tmp.write_text(json.dumps(s, indent=1), encoding="utf-8")
        os.replace(tmp, STATE)


def pull_month(conf, year, month, today):
    key = f"{year}-{month:02d}"
    last_day = calendar.monthrange(year, month)[1]
    over = dt.date(year, month, last_day) < today             # the month is finished
    tz = conf.get("timezone") or "America/Chicago"
    # Tracearr turns a bare date into UTC midnight (the evening before in the Americas),
    # so ask with noon UTC and let Tracearr apply the time zone to the day.
    window = dict(startDate=f"{key}-01T12:00:00Z", endDate=f"{key}-{last_day:02d}T12:00:00Z",
                  timezone=tz)
    rows, seen, page, total = [], set(), 1, None
    started = time.time()
    while True:
        d = get(conf, "/history", page=page, pageSize=PAGE, **window)
        if total is None:
            total = d.get("meta", {}).get("total", 0)
        data = d.get("data") or []
        for r in data:
            if r.get("id") not in seen:
                seen.add(r.get("id"))
                rows.append(trim(r))
        if not data or page * PAGE >= d.get("meta", {}).get("total", 0):
            break
        if page % 25 == 0:
            say(f"  {key}: page {page} of ~{-(-total // PAGE)} ({len(rows)} plays so far)")
        page += 1

    out = CACHE / f"plays-{key}.jsonl.gz"
    tmp = out.with_suffix(".tmp")
    with gzip.open(tmp, "wt", encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r, ensure_ascii=False, separators=(",", ":")) + "\n")
    os.replace(tmp, out)
    write_state(key, {"plays": len(rows), "tracearr_total": total, "finished_month": over,
                      "pulled": dt.datetime.now().isoformat(timespec="seconds")})
    flag = "" if len(rows) == total else f"  (Tracearr said {total})"
    say(f"{key}: {len(rows)} plays saved in {time.time() - started:.0f}s{flag}")
    return key, len(rows)


def main(argv):
    force = "--force" in argv
    nums = [a for a in argv if a.isdigit()]
    today = dt.date.today()
    year = int(nums[0]) if nums else today.year
    CACHE.mkdir(parents=True, exist_ok=True)
    conf = load_conf()
    try:
        health = get(conf, "/health", timeout=20)
    except Exception as ex:                                  # noqa: BLE001
        say(f"Tracearr cannot be reached: {ex}")
        return 1
    say("Tracearr is up. Servers:", ", ".join(f"{s.get('name')} ({'on' if s.get('online') else 'OFF'})"
                                              for s in health.get("servers", [])))

    state = read_state()
    todo = []
    for month in range(1, 13):
        if dt.date(year, month, 1) > today:
            break
        key = f"{year}-{month:02d}"
        done = state.get(key, {}).get("finished_month") and (CACHE / f"plays-{key}.jsonl.gz").exists()
        if done and not force:
            say(f"{key}: already saved ({state[key]['plays']} plays), skipped")
            continue
        todo.append(month)
    if not todo:
        say("Nothing to pull.")
        return 0

    started = time.time()
    failed = []
    with cf.ThreadPoolExecutor(max_workers=WORKERS) as pool:
        jobs = {pool.submit(pull_month, conf, year, m, today): m for m in todo}
        for job in cf.as_completed(jobs):
            m = jobs[job]
            try:
                job.result()
            except Exception as ex:                          # noqa: BLE001
                failed.append(m)
                say(f"{year}-{m:02d}: FAILED ({type(ex).__name__}: {ex})")
    total = sum(v.get("plays", 0) for k, v in read_state().items() if k.startswith(str(year)))
    say(f"Done in {(time.time() - started) / 60:.1f} min. {total} plays on file for {year}."
        + (f" FAILED months: {failed} - run it again." if failed else ""))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

"""KwickWrapped - step 2: turn the year's plays into each account's year in review.

Reads the private cache that pull.py filled and writes ONE data file:

    out/kwickwrapped-2026-jellyfin.json

That file is what you upload on the plugin's page in Jellyfin's dashboard. It holds,
per account, only the finished numbers and titles (no play-by-play list), plus one
"community" block that is the same for everybody and names no one.

    python compute.py                     # this year
    python compute.py 2026
    python compute.py 2026 --server "My Jellyfin"   # when Tracearr watches more than one server
    python compute.py 2026 --sample somebody        # also write out/sample-<name>.json for the preview page

The thresholds (who gets a full Wrapped), the time zone and the name and links the cards
use come from config.json (see kww_config.py). The console only ever prints totals and
titles, never a username.
"""

import collections
import datetime as dt
import gzip
import json
import math
import re
import sys
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CACHE = ROOT / "cache"
OUT = ROOT / "out"

UTC = dt.timezone.utc
# The plugin's own TV recap video is a play like any other in Tracearr. It is not something a
# member "watched this year", so it never counts.
RECAP_VIDEO = re.compile(r"^your kwickwrapped \d{4}$", re.I)


# ---------------------------------------------------------------- time

def parse(stamp):
    if not stamp:
        return None
    try:
        t = dt.datetime.fromisoformat(stamp.replace("Z", "+00:00"))
    except ValueError:
        return None
    return t if t.tzinfo else t.replace(tzinfo=UTC)


def _ms(v):
    try:
        return int(float(v or 0))
    except (TypeError, ValueError):
        return 0


# ---------------------------------------------------------------- reading and cleaning

def load_settings():
    return kww_config.load()


def servers_in_cache(year):
    """The server names Tracearr has plays for in the year's cache (how many plays each)."""
    names = collections.Counter()
    for path in sorted(CACHE.glob(f"plays-{year}-*.jsonl.gz")):
        with gzip.open(path, "rt", encoding="utf-8") as f:
            for line in f:
                names[json.loads(line).get("serverName") or ""] += 1
    names.pop("", None)
    return names


DEVICE_RULES = (
    # (words to look for in Tracearr's platform + product, the name members see).
    # First match wins, so the specific ones come before the general ones.
    # Your own apps go in config.json ("device_names") and are tried before these.
    (("roku",), "Roku"),
    (("chromecast",), "Chromecast"),
    (("android tv", "androidtv", "wholphin", "shield", "google tv"), "Android TV"),
    (("tvos", "apple tv"), "Apple TV"),
    (("infuse", "vidhub"), "Infuse"),
    (("tizen", "samsung"), "Samsung TV"),
    (("webos",), "LG TV"),
    (("xbox", "uwp"), "Xbox / Windows App"),
    (("ipados", "iphone", "ipad", "ios"), "iPhone / iPad"),
    (("streamyfin", "findroid", "android"), "Android Phone / Tablet"),
    (("media player", "tsukimi", "fladder", "windows", "macos", "linux", "desktop"), "Computer"),
    (("web", "chrome", "firefox", "safari", "edge"), "Web Browser"),
    (("kodi",), "Kodi"),
)
FIRE = re.compile(r"(?<![a-z])(aft[a-z0-9]{1,6}|fire ?tv|fire stick|firestick)(?![a-z])", re.I)


def own_devices(settings):
    """config.json's "device_names" ({"word": "Name Members See"}) in the shape of DEVICE_RULES."""
    names = settings.get("device_names") or {}
    if not isinstance(names, dict):
        return ()
    return tuple(((str(word).strip().lower(),), str(name).strip()[:40])
                 for word, name in names.items() if str(word).strip() and str(name).strip())


def device_name(row, own=()):
    """The kind of device a play was on. Never the device's own name, which can be personal."""
    hay = " ".join(str(row.get(k) or "") for k in ("platform", "product")).lower()
    for words, name in tuple(own) + DEVICE_RULES:
        if any(re.search(r"(?<![a-z])" + re.escape(w), hay) for w in words):
            if name == "Android TV" and FIRE.search(str(row.get("device") or "")):
                return "Fire TV"
            return name
    return (row.get("platform") or row.get("product") or "Other").strip()[:40] or "Other"


def read_plays(year, server, settings):
    """Every usable play of `year` on `server`, cleaned. Yields dicts."""
    seen = set()
    floor = settings["min_play_seconds"] * 1000
    skip = {t.strip().lower() for t in settings["exclude_titles"] if t.strip()}
    offset = kww_config.offset_hours(settings.get("timezone") or "America/Chicago")
    own = own_devices(settings)
    counts = collections.Counter()
    for path in sorted(CACHE.glob(f"plays-{year}-*.jsonl.gz")):
        with gzip.open(path, "rt", encoding="utf-8") as f:
            for line in f:
                r = json.loads(line)
                counts["rows"] += 1
                if (r.get("serverName") or "").lower() != server.lower():
                    continue
                counts["on_server"] += 1
                if r.get("id") in seen:
                    counts["duplicate"] += 1
                    continue
                seen.add(r.get("id"))
                start = parse(r.get("startedAt"))
                if not start or not r.get("username"):
                    counts["no_time_or_user"] += 1
                    continue
                local = start + dt.timedelta(hours=offset(start))
                if local.year != year:
                    counts["other_year"] += 1
                    continue
                kind = r.get("mediaType") or "other"
                total = _ms(r.get("totalDurationMs"))
                watched = _ms(r.get("durationMs")) or _ms(r.get("progressMs"))
                if total > 0:
                    watched = min(watched, int(total * 1.1))      # a play cannot be longer than the thing
                watched = min(watched, 8 * 3600 * 1000)
                if watched < floor:
                    counts["too_short"] += 1
                    continue
                if kind == "episode":
                    title = r.get("showTitle") or r.get("mediaTitle")
                elif kind == "track":
                    title = r.get("artistName") or r.get("mediaTitle")
                else:
                    title = r.get("mediaTitle")
                if not title:
                    counts["no_title"] += 1
                    continue
                if title.strip().lower() in skip:
                    counts["excluded_title"] += 1
                    continue
                if RECAP_VIDEO.match(title.strip()):
                    counts["recap_video"] += 1
                    continue
                counts["kept"] += 1
                yield {
                    "user": r["username"], "uid": r.get("userId"), "kind": kind, "title": title.strip(),
                    "episode": r.get("mediaTitle") if kind == "episode" else None,
                    "year": r.get("year"), "start": start, "local": local, "ms": watched,
                    "device": device_name(r, own), "img": r.get("thumbPath"), "runtime": total,
                    "season": r.get("seasonNumber"), "ep": r.get("episodeNumber"),
                }
    read_plays.counts = counts


# ---------------------------------------------------------------- the numbers

def hours(ms):
    return round(ms / 3_600_000, 1)


def spread_over_hours(start, ms, buckets):
    """Add a play's time to the 24 UTC-hour buckets it ran through."""
    left, t = ms, start
    while left > 0:
        nxt = (t + dt.timedelta(hours=1)).replace(minute=0, second=0, microsecond=0)
        part = min(left, int((nxt - t).total_seconds() * 1000))
        buckets[t.hour] += part
        left -= part
        t = nxt


def longest_streak(days):
    best = run = 0
    best_end = prev = None
    for d in sorted(days):
        run = run + 1 if prev and (d - prev).days == 1 else 1
        if run > best:
            best, best_end = run, d
        prev = d
    if not best:
        return None
    return {"days": best, "from": (best_end - dt.timedelta(days=best - 1)).isoformat(), "to": best_end.isoformat()}


# ---------------------------------------------------------------------------------------
# NO MEMBER COUNTS. A rule of this project: never show how many members a server has.
# The data file is sent to each member's browser, so anything in it can be read by a member
# even if no card prints it. So the file never holds how many members there are, how many
# watched a title, or any pair of numbers the total could be worked out from.
# check_no_counts() below refuses to write a file that breaks this.
# ---------------------------------------------------------------------------------------

def fan_place(rank, fans):
    """Where a member stands among one show's fans: 1, 2, 3, "top10" or None.
    Only when there is a crowd to be ahead of. Never the size of the crowd."""
    if not rank:
        return None
    if rank == 1 and fans >= 3:
        return 1
    if rank <= 3 and fans >= 10:
        return rank
    if fans >= 20 and rank <= math.ceil(fans * 0.1):
        return "top10"
    return None


def standing(rank, total):
    """Where a member stands by hours watched, as ONE thing: their place for the ten biggest
    watchers, a percentage for the rest of the top half, nothing for the lower half.
    Never both (place / percentage = the total) and never a place far down the list
    (#250 says there are at least 250 members)."""
    if rank <= 10:
        return {"rank": rank}
    pct = max(1, math.ceil(rank * 100 / total))
    return {"top_pct": pct} if pct <= 50 else {}


def check_no_counts(data):
    """Stop before writing a file that would give the number of members away."""
    banned = {"of", "members", "fans"}

    def walk(node, where):
        if isinstance(node, dict):
            for key, value in node.items():
                if key in banned:
                    raise SystemExit(f"STOPPED: the data file would hold a member count ('{key}' in {where}).")
                walk(value, where)
        elif isinstance(node, list):
            for value in node:
                walk(value, where)

    walk(data.get("community"), "the everybody card")
    for rec in data["users"].values():
        walk(rec, "an account")
        if "rank" in rec and "top_pct" in rec:
            raise SystemExit("STOPPED: an account holds both a place and a percentage, which gives the total away.")
        if rec.get("rank", 0) > 10:
            raise SystemExit("STOPPED: an account holds a place below the top ten.")


def build(year, server, settings):
    by_user = collections.defaultdict(list)
    for p in read_plays(year, server, settings):
        by_user[p["user"]].append(p)
    counts = read_plays.counts

    video = ("episode", "movie")
    # who watched how much of each show / movie - for "you are the #3 fan" and the community card
    show_fans = collections.defaultdict(collections.Counter)      # title -> user -> ms
    movie_fans = collections.defaultdict(collections.Counter)
    img_for = {}                                                  # (kind, title) -> newest picture path
    img_when = {}
    for user, plays in by_user.items():
        for p in plays:
            if p["kind"] == "episode":
                show_fans[p["title"]][user] += p["ms"]
            elif p["kind"] == "movie":
                movie_fans[(p["title"], p["year"])][user] += p["ms"]
            key = (p["kind"], p["title"])
            if p["img"] and (key not in img_when or p["start"] > img_when[key]):
                img_when[key], img_for[key] = p["start"], p["img"]

    fan_floor = settings["fan_minutes"] * 60000
    show_rank = {}                                                # title -> {user: rank}, fans
    for title, fans in show_fans.items():
        real = [(u, ms) for u, ms in fans.items() if ms >= fan_floor]
        real.sort(key=lambda x: -x[1])
        show_rank[title] = ({u: i + 1 for i, (u, _) in enumerate(real)}, len(real))

    users = {}
    totals = {}
    last_day = dt.date(year, 1, 1)
    for user, plays in by_user.items():
        vids = [p for p in plays if p["kind"] in video]
        total_ms = sum(p["ms"] for p in vids)
        totals[user] = total_ms
        if vids:
            last_day = max(last_day, max(p["local"].date() for p in vids))

    enough = {u for u, ms in totals.items()
              if ms >= settings["min_hours"] * 3_600_000
              and sum(1 for p in by_user[u] if p["kind"] in video) >= settings["min_plays"]}
    ranked = sorted(enough, key=lambda u: -totals[u])
    place = {u: i + 1 for i, u in enumerate(ranked)}

    for user, plays in by_user.items():
        vids = sorted((p for p in plays if p["kind"] in video), key=lambda p: p["start"])
        music = [p for p in plays if p["kind"] == "track"]
        rec = {"v": 1, "year": year, "server": server, "enough": user in enough,
               "hours": hours(totals[user]), "plays": len(vids)}
        if user not in enough:
            users[user.lower()] = rec
            continue

        shows = collections.Counter()
        show_eps = collections.defaultdict(set)
        movies = collections.Counter()
        movie_runtime = collections.Counter()
        per_day = collections.Counter()
        day_titles = collections.defaultdict(collections.Counter)
        day_eps = collections.defaultdict(collections.Counter)
        months = [0] * 12
        weekdays = [0] * 7
        by_hour = [0] * 24
        devices = collections.Counter()
        for p in vids:
            d = p["local"].date()
            per_day[d] += p["ms"]
            day_titles[d][p["title"]] += p["ms"]
            months[d.month - 1] += p["ms"]
            weekdays[d.weekday()] += p["ms"]
            spread_over_hours(p["start"], p["ms"], by_hour)
            devices[p["device"]] += p["ms"]
            if p["kind"] == "episode":
                shows[p["title"]] += p["ms"]
                show_eps[p["title"]].add((p["season"], p["ep"], p["episode"]))
                day_eps[d][p["title"]] += 1
            else:
                movies[(p["title"], p["year"])] += p["ms"]
                movie_runtime[(p["title"], p["year"])] = max(movie_runtime[(p["title"], p["year"])], p["runtime"])

        top_shows = []
        for title, ms in shows.most_common(settings["top_shows"]):
            ranks, fans = show_rank.get(title, ({}, 0))
            entry = {"title": title, "hours": hours(ms), "episodes": len(show_eps[title]),
                     "img": img_for.get(("episode", title))}
            fan = fan_place(ranks.get(user), fans)
            if fan:
                entry["fan"] = fan
            top_shows.append(entry)
        # "times" = how many full viewings the watched time adds up to. A movie paused and picked
        # up again later is several plays in Tracearr but one viewing here.
        top_movies = [{"title": t, "year": y, "hours": hours(ms),
                       "times": max(1, round(ms / movie_runtime[(t, y)])) if movie_runtime[(t, y)] else 1,
                       "img": img_for.get(("movie", t))}
                      for (t, y), ms in movies.most_common(settings["top_movies"])]

        binge_day, binge_ms = max(per_day.items(), key=lambda x: x[1])
        binge_title, binge_title_ms = day_titles[binge_day].most_common(1)[0]
        first = vids[0]
        total_dev = sum(devices.values()) or 1
        rec.update({
            "through": last_day.isoformat(),
            "days_active": len(per_day),
            "counts": {"shows": len(shows), "movies": len(movies),
                       "episodes": sum(len(v) for v in show_eps.values())},
            "top_shows": top_shows,
            "top_movies": top_movies,
            "binge": {"date": binge_day.isoformat(), "hours": min(hours(binge_ms), 24.0),
                      "title": binge_title, "title_hours": min(hours(binge_title_ms), 24.0),
                      "episodes": day_eps[binge_day].get(binge_title, 0)},
            "months": [hours(m) for m in months],
            "top_month": max(range(12), key=lambda i: months[i]) + 1,
            "weekdays": [hours(w) for w in weekdays],                 # Monday first
            "hours_utc": [round(h / 3_600_000, 2) for h in by_hour],  # the page shifts these to the viewer's clock
            "streak": longest_streak(per_day.keys()),
            "first": {"title": first["title"], "date": first["local"].date().isoformat(),
                      "kind": first["kind"]},
            "devices": [{"name": n, "pct": round(ms * 100 / total_dev)} for n, ms in devices.most_common(3)],
        })
        rec.update(standing(place[user], len(ranked)))
        if music:
            artists = collections.Counter()
            for p in music:
                artists[p["title"]] += p["ms"]
            m_ms = sum(artists.values())
            if m_ms >= 3_600_000:
                rec["music"] = {"hours": hours(m_ms),
                                "top_artists": [{"name": a, "hours": hours(ms)} for a, ms in artists.most_common(3)]}
        users[user.lower()] = rec

    # the card everybody gets: totals for the whole server, titles only, no names
    all_days = collections.Counter()
    for user in enough:
        for p in by_user[user]:
            if p["kind"] in video:
                all_days[p["local"].date()] += p["ms"]
    top_show = sorted(show_rank.items(), key=lambda kv: (-kv[1][1], -sum(show_fans[kv[0]].values())))[:5]
    top_movie = sorted(movie_fans.items(), key=lambda kv: (-sum(1 for ms in kv[1].values() if ms >= fan_floor),
                                                           -sum(kv[1].values())))[:5]
    busiest = max(all_days.items(), key=lambda x: x[1]) if all_days else None
    # No member counts in here (see NO MEMBER COUNTS above): titles and hours only.
    community = {
        "hours": round(sum(totals[u] for u in enough) / 3_600_000),
        "plays": sum(1 for u in enough for p in by_user[u] if p["kind"] in video),
        "top_shows": [{"title": t, "hours": round(sum(show_fans[t].values()) / 3_600_000),
                       "img": img_for.get(("episode", t))} for t, _ in top_show],
        "top_movies": [{"title": t, "year": y, "img": img_for.get(("movie", t))} for (t, y), f in top_movie],
        "busiest_day": {"date": busiest[0].isoformat(), "hours": round(busiest[1] / 3_600_000)} if busiest else None,
    }
    # For this computer's console only; never written to the file.
    office = {
        "shows": [(t, fans) for t, (_, fans) in top_show],
        "movies": [(t, sum(1 for ms in f.values() if ms >= fan_floor)) for (t, y), f in top_movie],
    }
    data = {
        "v": 1, "year": year, "server": server, "through": last_day.isoformat(),
        "built": dt.datetime.now().isoformat(timespec="seconds"),
        "settings": {k: settings[k] for k in ("min_play_seconds", "min_hours", "min_plays")},
        "community": community, "users": users,
    }
    # The name on the cards, the site and the community links, so the plugin needs no typing.
    # (Whatever is typed on the plugin's own page wins over these.)
    about = kww_config.host(settings)
    if about:
        data["host"] = about
    return data, counts, totals, enough, office


def pick_server(year, argv, settings):
    """Which of Tracearr's servers this is for: --server, else config.json's tracearr_server,
    else the only one there is. Stops with the list when it cannot tell."""
    if "--server" in argv:
        return argv[argv.index("--server") + 1]
    if str(settings.get("tracearr_server") or "").strip():
        return settings["tracearr_server"].strip()
    names = servers_in_cache(year)
    if len(names) == 1:
        return next(iter(names))
    if not names:
        raise SystemExit(f"There are no plays for {year} in cache/ yet. Run pull.py first.")
    listed = ", ".join(f'"{n}" ({c} plays)' for n, c in names.most_common())
    raise SystemExit("Tracearr has plays from more than one server: " + listed.encode("ascii", "replace").decode()
                     + '. Say which one is your Jellyfin with "tracearr_server" in config.json.')


def main(argv):
    nums = [a for a in argv if a.isdigit()]
    year = int(nums[0]) if nums else dt.date.today().year
    sample = argv[argv.index("--sample") + 1] if "--sample" in argv else None
    settings = load_settings()
    server = pick_server(year, argv, settings)
    data, counts, totals, enough, office = build(year, server, settings)
    if not data["users"]:
        raise SystemExit(f'No plays were found for "{server}" in {year}. Check the server name (Tracearr > Servers) and that pull.py has run.')
    poster_note = None
    if "--no-posters" not in argv:
        import posters
        poster_note = posters.fix(data) + "\n  " + posters.add_ids(data)
    check_no_counts(data)
    OUT.mkdir(parents=True, exist_ok=True)
    out = OUT / f"kwickwrapped-{year}-jellyfin.json"
    out.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")

    hrs = sorted(totals[u] / 3_600_000 for u in enough)
    print(f"{server} {year}, through {data['through']}")
    print("  plays read:", dict(counts))
    print(f"  accounts seen: {len(totals)}   with a full Wrapped: {len(enough)}   short card: {len(totals) - len(enough)}")
    if hrs:
        mid = hrs[len(hrs) // 2]
        print(f"  hours per account: middle {mid:.0f}, top tenth starts at {hrs[int(len(hrs) * .9)]:.0f}, most {hrs[-1]:.0f}")
    c = data["community"]
    print(f"  everyone together: {c['hours']} hours, {c['plays']} plays")
    print("  most-watched shows:", "; ".join(f"{t} ({n})" for t, n in office["shows"]).encode("ascii", "replace").decode())
    print("  most-watched movies:", "; ".join(f"{t} ({n})" for t, n in office["movies"]).encode("ascii", "replace").decode())
    if poster_note:
        print(" ", poster_note)
    print(f"  wrote {out.name}: {out.stat().st_size / 1024:.0f} KB")
    if sample:
        rec = data["users"].get(sample.lower())
        if rec:
            one = {k: data[k] for k in ("v", "year", "server", "through", "built", "host", "community") if k in data}
            one["me"] = rec
            (OUT / f"sample-{sample.lower()}.json").write_text(json.dumps(one, ensure_ascii=False, indent=1), encoding="utf-8")
            print(f"  wrote sample-{sample.lower()}.json")
        else:
            print("  the --sample account was not found on this server")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

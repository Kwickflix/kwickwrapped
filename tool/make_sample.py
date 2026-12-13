"""KwickWrapped - write the made-up sample data in sample/.

Nobody in it is real. It invents a year of plays for about three dozen made-up accounts,
runs them through compute.py exactly as real plays are, and writes:

    sample/kwickwrapped-sample.json   a whole data file, the shape you upload to the plugin
    sample/sample-member.json         one account's part of it, for web/preview.html and make_video.py

Uses: try the plugin before pulling your own data (make a Jellyfin user named  sample , upload
kwickwrapped-sample.json on the plugin's page and sign in as that user), look at the cards in
web/preview.html, and run the test bench without any data of your own.

    python make_sample.py            # the same file every time for the same year
    python make_sample.py 2026
"""

import datetime as dt
import gzip
import json
import random
import sys
import tempfile
from pathlib import Path

import compute
import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
SAMPLE = ROOT / "sample"

SHOWS = ["Harbor Street", "The Lighthouse Keepers", "Paper Kingdoms", "Night Shift Diner", "Orbit Nine",
         "The Long Winter Road", "Copper Canyon", "Second Chance Garage", "Tidewater", "The Understudy",
         "Brass and Bone", "Mapmakers", "Quiet Hours", "The Ferryman's Daughter", "Static",
         "Old Mill Lane", "Kitchen Table Stories", "The Last Signal", "Greenhouse", "Northbound"]
MOVIES = [("The Clockmaker's Apprentice", 2021), ("Salt and Stars", 2019), ("Midnight at the Orchard", 2023),
          ("Runaway Balloon", 2015), ("The Seventh Lantern", 2024), ("Paper Planes Over Lisbon", 2018),
          ("Cold Harbor", 2022), ("A Field of Small Lights", 2020), ("The Great Marmalade Heist", 2017),
          ("Echoes of Tomorrow", 2025), ("Dust Road", 2016), ("The Violin Thief", 2023),
          ("Summer of the Kites", 2014), ("Iron Lullaby", 2021), ("Three Doors Down the Hall", 2024),
          ("The Cartographer", 2019), ("Low Tide", 2022), ("Snowed In at Juniper Lodge", 2020),
          ("The Quiet Astronaut", 2025), ("Pocketful of Thunder", 2018), ("Lanterns for Elsie", 2023),
          ("The Night Bus to Anywhere", 2021), ("Honeycomb", 2024), ("Last Train from Alder Creek", 2017)]
ARTISTS = ["The Paper Lanterns", "Juniper Vale", "Low Tide Radio", "Mara Quill"]
NAMES = ["sample", "alex", "sam.r", "movienight", "thegranthams", "jordan88", "casey", "riley_k", "the-den",
         "morgan", "upstairs-tv", "pat", "quinn", "basement", "taylor.m", "jamie", "nightowl", "robin",
         "drew", "livingroom", "avery", "charlie.b", "frankie", "skyler", "harper", "kitchen-tablet",
         "reese", "emerson", "sunday-matinee", "dana", "finley", "guestroom", "kai", "lennox", "marlowe", "noel"]
DEVICES = [("Android TV", "Jellyfin Android TV"), ("Roku", "Jellyfin Roku"), ("Chrome", "Jellyfin Web"),
           ("iOS", "Jellyfin Mobile (iOS)"), ("tvOS", "Swiftfin"), ("Android", "Jellyfin Android"),
           ("Tizen", "Jellyfin Tizen"), ("webOS", "Jellyfin webOS")]
HABITS = {"night": (20, 21, 22), "evening": (18, 19, 20), "day": (10, 11, 12, 13, 14), "early": (5, 6, 7)}   # local hours
NO_ID = {"sample", "the-den", "guestroom"}       # matched by name only, as accounts with no Jellyfin id are
QUIET = {"guestroom", "kitchen-tablet", "dana", "noel", "kai", "reese", "pat", "basement"}


def plays_for(rng, name, year, number):
    """One made-up account's plays for the year, as Tracearr rows trimmed the way pull.py trims them."""
    quiet = name in QUIET
    star = name == "sample"                                      # the account the README tells you to try: a full year
    shows = rng.sample(SHOWS, k=2 if quiet else 9 if star else rng.randint(4, 9))
    weights = [rng.random() ** 2 + 0.05 for _ in shows]
    movies = rng.sample(MOVIES, k=2 if quiet else 14 if star else rng.randint(4, 14))
    devices = rng.sample(DEVICES, k=3 if star else rng.randint(1, 3))
    dev_weights = [3, 1.2, 0.5][:len(devices)]
    habit = HABITS["night" if star else rng.choice(list(HABITS))]
    seasons = {s: [1, 1] for s in shows}
    days_in_year = (dt.date(year, 12, 31) - dt.date(year, 1, 1)).days + 1
    active = sorted(rng.sample(range(days_in_year), k=rng.randint(3, 8) if quiet else 230 if star else rng.randint(60, 250)))
    # a run of days in a row, so there is a streak worth a slide
    if not quiet:
        start = rng.randint(0, days_in_year - 40)
        active = sorted(set(active) | set(range(start, start + (23 if star else rng.randint(5, 30)))))
    rows = []
    uid = "%032x" % rng.getrandbits(128)

    def row(kind, start, watched, total, **extra):
        platform, product = rng.choices(devices, dev_weights)[0]
        number[0] += 1
        base = {"id": "sample-%07d" % number[0], "serverName": "Jellyfin", "mediaType": kind,
                "startedAt": start.strftime("%Y-%m-%dT%H:%M:%SZ"), "durationMs": int(watched * 60000),
                "totalDurationMs": int(total * 60000), "platform": platform, "product": product,
                "userId": uid, "username": name}
        base.update(extra)
        rows.append(base)

    for d in active:
        date = dt.date(year, 1, 1) + dt.timedelta(days=d)
        # the habit is in local time; the plays are stamped in world time, six hours on (US Central)
        when = dt.datetime(date.year, date.month, date.day, tzinfo=dt.timezone.utc) + dt.timedelta(
            hours=rng.choice(habit) + 6, minutes=rng.randint(0, 59))
        if rng.random() < (0.5 if quiet else 0.16):
            title, made = rng.choice(movies)
            length = rng.randint(92, 148)
            row("movie", when, length * rng.uniform(0.85, 1.0), length, mediaTitle=title, year=made)
            continue
        show = rng.choices(shows, weights)[0]
        binge = rng.random() < 0.06
        for _ in range(1 if quiet else (rng.randint(5, 11) if binge else rng.randint(1, 3))):
            season, episode = seasons[show]
            row("episode", when, rng.uniform(34, 44), 44, mediaTitle=f"Episode {episode}", showTitle=show,
                seasonNumber=season, episodeNumber=episode)
            seasons[show] = [season + 1, 1] if episode >= 10 else [season, episode + 1]
            when += dt.timedelta(minutes=46)
    if not quiet and rng.random() < 0.3:
        for _ in range(rng.randint(40, 160)):
            date = dt.date(year, 1, 1) + dt.timedelta(days=rng.choice(active))
            when = dt.datetime(date.year, date.month, date.day, 15, rng.randint(0, 59), tzinfo=dt.timezone.utc)
            row("track", when, rng.uniform(2.5, 4.5), 4.5, mediaTitle="A Song", artistName=rng.choice(ARTISTS))
    return uid, rows


def write_cache(year, folder):
    """Write the made-up year's plays into `folder`, laid out the way pull.py lays out cache/.
    Returns each made-up account's made-up Jellyfin id. The same plays every time for the same year."""
    rng = random.Random(year * 7919)
    number = [0]
    ids, by_month = {}, {}
    for name in NAMES:
        uid, rows = plays_for(rng, name, year, number)
        ids[name] = uid
        for r in rows:
            by_month.setdefault(r["startedAt"][:7], []).append(r)
    for month, rows in by_month.items():
        if not month.startswith(str(year)):
            continue                                             # a late-night play that spilled into January
        with gzip.open(Path(folder) / f"plays-{month}.jsonl.gz", "wt", encoding="utf-8") as f:
            for r in rows:
                f.write(json.dumps(r, separators=(",", ":")) + "\n")
    return ids


def main(argv):
    nums = [a for a in argv if a.isdigit()]
    year = int(nums[0]) if nums else dt.date.today().year
    settings = dict(kww_config.DEFAULTS)                         # the plain defaults, not your own config.json
    real_cache = compute.CACHE
    with tempfile.TemporaryDirectory(prefix="kww-sample-") as tmp:
        ids = write_cache(year, tmp)
        compute.CACHE = Path(tmp)
        try:
            data, counts, totals, enough, _ = compute.build(year, "Jellyfin", settings)
        finally:
            compute.CACHE = real_cache
    for name, rec in data["users"].items():
        if name not in NO_ID:
            rec["uid"] = ids[name]
    data["built"] = f"{year}-12-31T23:59:59"                     # so the same year always gives the same file
    compute.check_no_counts(data)

    SAMPLE.mkdir(parents=True, exist_ok=True)
    whole = SAMPLE / "kwickwrapped-sample.json"
    whole.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    one = {k: data[k] for k in ("v", "year", "server", "through", "built", "community")}
    one["me"] = data["users"]["sample"]
    (SAMPLE / "sample-member.json").write_text(json.dumps(one, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"made-up year {year}: {len(data['users'])} accounts, {len(enough)} with a full Wrapped, "
          f"{counts['kept']} plays kept; wrote {whole.name} ({whole.stat().st_size / 1024:.0f} KB) and sample-member.json")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

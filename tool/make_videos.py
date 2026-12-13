"""KwickWrapped - step 3 (optional): the TV recap. Every member's year as a video.

The Jellyfin apps on TVs cannot show the cards, but they can all play a video. This makes
one short video per account from the data file compute.py wrote, plus the two things that
go with them, all in out/tv/<year>/:

    <32 letters and numbers>.mp4   one per account (the name is a scramble of the account
                                   name, so the folder does not list who is who)
    everyone.mp4                   what anybody without a video of their own is shown
    poster.jpg                     the picture the video wears in Jellyfin

Upload the whole folder on the plugin's page in Jellyfin (Dashboard > Plugins > KwickWrapped >
On TVs > Upload Videos), or run  python send.py --tv , then tick Show It On TVs.

    python make_videos.py              # this year; accounts that still exist on your Jellyfin
    python make_videos.py 2026 --all   # every account in the data file, gone or not
    python make_videos.py --limit 3    # just three, to see what they look like
    python make_videos.py --force      # make them all again
    python make_videos.py --clean      # also delete videos of accounts no longer in the list
    python make_videos.py --data C:/Downloads/kwickwrapped-2026-jellyfin.json
                                       # a data file from somewhere else, such as the one the
                                       # plugin's page hands you (Download The Data File)
    python make_videos.py --out D:/somewhere   # write the videos there instead of out/tv

A video is only made again when that account's numbers (or the look) changed, so run it as
often as you like. About ten seconds and 5 to 8 MB per account on an ordinary computer.

Needs:  pip install pillow numpy qrcode   and ffmpeg on the PATH.

The folder is PRIVATE (each video is one person's year). The console prints counts only.
"""

import concurrent.futures as cf
import datetime as dt
import hashlib
import json
import shutil
import sys
import threading
import time
from pathlib import Path

import kww_config
import make_video

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
OUT = ROOT / "out"
LOOK_VERSION = 1                      # raise when the slides change, so every video is made again


def file_key(name):
    """The video's file name for an account. The plugin works out the same name (TvStore.FileKey)."""
    return hashlib.sha256(("kww-tv|" + name.strip().lower()).encode("utf-8")).hexdigest()[:32]


def stamp_of(*parts):
    return hashlib.sha1(json.dumps(parts, sort_keys=True, ensure_ascii=False).encode("utf-8")).hexdigest()


def main(argv):
    def named(flag):
        return argv[argv.index(flag) + 1] if flag in argv and argv.index(flag) + 1 < len(argv) else None

    given, elsewhere = named("--data"), named("--out")
    nums = [a for a in argv if a.isdigit() and len(a) == 4 and a not in (given, elsewhere)]
    year = int(nums[0]) if nums else dt.date.today().year
    force, everybody, clean = "--force" in argv, "--all" in argv, "--clean" in argv
    limit = int(named("--limit")) if "--limit" in argv else None
    workers = int(named("--workers")) if "--workers" in argv else 2

    path = Path(given) if given else OUT / f"kwickwrapped-{year}-jellyfin.json"
    if not path.exists():
        print(f"{path.name} is not there. Either run pull.py and compute.py first, or download it from the "
              "plugin's page in Jellyfin (Download The Data File) and name it with --data.")
        return 1
    if not shutil.which("ffmpeg"):
        print("ffmpeg was not found. Install it and make sure typing  ffmpeg  in a terminal works.")
        return 1
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except ValueError:
        print(f"{path.name} could not be read: it is not a KwickWrapped data file.")
        return 1
    if given and not nums:
        year = int(data.get("year") or year)                     # a named file says which year it is
    tv = Path(elsewhere) if elsewhere else OUT / "tv"
    config = kww_config.load()
    look = make_video.look_for(data, config)
    tz = config.get("timezone") or "America/Chicago"
    shared = {k: data[k] for k in ("v", "year", "server", "through", "built", "host", "community") if k in data}
    common = stamp_of(LOOK_VERSION, look, tz, data.get("community"), data.get("through"))

    users = data.get("users") or {}
    known = {name: rec for name, rec in users.items() if rec.get("uid")}
    if everybody or not known:
        chosen = users
        why = "every account in the data file" if everybody else \
              "every account in the data file (none is matched to a Jellyfin account: jellyfin_key is not set)"
    else:
        chosen = known
        why = "accounts that still exist on your Jellyfin (--all for every account in the data file)"

    folder = tv / str(year)
    folder.mkdir(parents=True, exist_ok=True)
    stamps_file = tv / f"made-{year}.json"
    try:
        stamps = json.loads(stamps_file.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        stamps = {}

    jobs = []                                                    # (file name, data for the video, stamp)
    for name, rec in chosen.items():
        key = file_key(name) + ".mp4"
        jobs.append((key, dict(shared, me=rec), stamp_of(common, rec)))
    wanted = {j[0] for j in jobs}
    todo = [j for j in jobs if force or stamps.get(j[0]) != j[2] or not (folder / j[0]).is_file()]
    every = ("everyone.mp4", dict(shared), stamp_of(common, "everyone"))
    if force or stamps.get(every[0]) != every[2] or not (folder / every[0]).is_file():
        todo.insert(0, every)
    if limit is not None:
        todo = todo[:limit]

    print(f"{year}: {len(users)} accounts in the data file; making videos for {len(chosen)}: {why}.")
    print(f"  already made and unchanged: {len(jobs) + 1 - len(todo) if limit is None else 'not counted with --limit'}"
          f"   to make now: {len(todo)}   name on the slides: {'set' if look['brand'] != 'Jellyfin' else 'Jellyfin (no brand set)'}"
          f"   QR code: {'yes' if look['page'] else 'no (no share_page or jellyfin_url)'}")

    make_video.picture(folder / "poster.jpg", year, look)
    lock = threading.Lock()
    done = {"n": 0, "failed": 0, "seconds": 0.0, "bytes": 0}
    started = time.time()
    poster_cache = ROOT / "cache" / "posters"

    def one(job):
        name, payload, stamp = job
        making = folder / (name[:-4] + ".making.mp4")            # only a finished video gets its real name
        try:
            rep = make_video.render(payload, making, tz=tz, poster_cache=poster_cache, look=look)
            making.replace(folder / name)
            with lock:
                stamps[name] = stamp
                done["n"] += 1
                done["seconds"] += rep["length"]
                done["bytes"] += (folder / name).stat().st_size
                if done["n"] % 10 == 0 or done["n"] == len(todo):
                    stamps_file.write_text(json.dumps(stamps), encoding="utf-8")
                    print(f"  {done['n']} of {len(todo)} made ({(time.time() - started) / 60:.1f} min)", flush=True)
        except (Exception, SystemExit) as ex:                    # noqa: BLE001 - one bad video must not stop the rest
            making.unlink(missing_ok=True)
            with lock:
                done["failed"] += 1
                first = str(ex).splitlines()[0][:160] if str(ex) else type(ex).__name__
                print(f"  one video could not be made: {type(ex).__name__}: {first}".encode("ascii", "replace").decode(), flush=True)

    if todo:
        with cf.ThreadPoolExecutor(max_workers=max(1, workers)) as pool:
            list(pool.map(one, todo))
        stamps_file.write_text(json.dumps(stamps), encoding="utf-8")

    for p in folder.glob("*.making.mp4"):
        p.unlink(missing_ok=True)
    stale = [p for p in folder.glob("*.mp4") if p.name != "everyone.mp4" and p.name not in wanted]
    if clean:
        for p in stale:
            p.unlink()
            stamps.pop(p.name, None)
        stamps_file.write_text(json.dumps(stamps), encoding="utf-8")
    have = [p for p in folder.glob("*.mp4")]
    total = sum(p.stat().st_size for p in have)
    print(f"Made {done['n']}" + (f", FAILED {done['failed']} (run it again)" if done["failed"] else "")
          + f". The folder now holds {len(have)} videos and the picture, {total / 1048576:.0f} MB.")
    if stale:
        print(f"  {len(stale)} videos belong to accounts no longer in the list: "
              + ("deleted." if clean else "left alone (--clean deletes them)."))
    print(f"  {folder}")
    return 1 if done["failed"] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

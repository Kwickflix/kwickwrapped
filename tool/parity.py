"""KwickWrapped - the same plays for the plugin and for the tool, to check they agree.

Since 1.2.0.0 the plugin can work the year out by itself (its WrappedBuilder is compute.py
written again in C#). The two must give the same answer. This writes one year of plays out
in the plugin's own format, together with what compute.py makes of those plays, and
test_plugin.py hands both to the test bench, which runs the plugin's builder on the plays
and compares the two results account by account.

    case(year, server, settings, folder) writes into `folder`:
        plays.jsonl      every play of that server in the cache, one line each, in the plugin's format
        expected.json    what compute.build() makes of them (before posters and ids are added)
        case.json        the settings both sides use

It reads whatever compute.CACHE points at: your own cache/, or the made-up plays that
make_sample.py writes. Nothing is printed, and the folder is the caller's to delete: with
your own data it holds what each member watched.
"""

import gzip
import json
from pathlib import Path

import compute

KINDS = {"episode": "e", "movie": "m", "track": "t"}


def _line(r, own):
    """One cache row as one line of a plugin plays file (the same choices compute.read_plays makes)."""
    kind = r.get("mediaType") or "other"
    if kind == "episode":
        title = r.get("showTitle") or r.get("mediaTitle")
    elif kind == "track":
        title = r.get("artistName") or r.get("mediaTitle")
    else:
        title = r.get("mediaTitle")
    out = {"t": r.get("startedAt"), "n": r.get("username"), "k": KINDS.get(kind, "o"), "s": title or "",
           "ms": compute._ms(r.get("durationMs")) or compute._ms(r.get("progressMs"))}
    if kind == "episode" and r.get("mediaTitle") is not None:
        out["e"] = r["mediaTitle"]
    if r.get("year") is not None:
        out["y"] = r["year"]
    if compute._ms(r.get("totalDurationMs")) > 0:
        out["rt"] = compute._ms(r.get("totalDurationMs"))
    if r.get("seasonNumber") is not None:
        out["sn"] = r["seasonNumber"]
    if r.get("episodeNumber") is not None:
        out["en"] = r["episodeNumber"]
    out["dk"] = compute.device_name(r, own)
    if r.get("thumbPath"):
        out["img"] = r["thumbPath"]
    if r.get("id"):
        out["id"] = r["id"]
    return out


def case(year, server, settings, folder):
    """Write plays.jsonl, expected.json and case.json into `folder`. Returns how many plays were written."""
    folder = Path(folder)
    own = compute.own_devices(settings)
    written = 0
    with open(folder / "plays.jsonl", "w", encoding="utf-8", newline="\n") as out:
        for path in sorted(compute.CACHE.glob(f"plays-{year}-*.jsonl.gz")):
            with gzip.open(path, "rt", encoding="utf-8") as f:
                for line in f:
                    r = json.loads(line)
                    if (r.get("serverName") or "").lower() != server.lower():
                        continue
                    if not r.get("startedAt") or not r.get("username"):
                        continue
                    out.write(json.dumps(_line(r, own), ensure_ascii=False, separators=(",", ":")) + "\n")
                    written += 1
    data = compute.build(year, server, settings)[0]
    compute.check_no_counts(data)
    (folder / "expected.json").write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    about = {k: settings[k] for k in ("min_play_seconds", "min_hours", "min_plays", "top_shows", "top_movies",
                                      "fan_minutes", "exclude_titles")}
    about.update({"year": year, "server": server, "zone": settings.get("timezone") or "America/Chicago",
                  "built": data["built"], "host": data.get("host") or {}})
    (folder / "case.json").write_text(json.dumps(about, ensure_ascii=False), encoding="utf-8")
    return written

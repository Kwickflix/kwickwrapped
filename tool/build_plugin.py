"""KwickWrapped - build the Jellyfin plugin and the small "repo" Jellyfin installs it from.

Most people never need this: Jellyfin installs the ready-made plugin from the address in the
README. Run it only if you changed the plugin's code or the cards.

What it makes, in plugin/repo/:

    kwickwrapped_<version>.zip   the plugin (one dll)
    manifest.json                the list Jellyfin reads when you add the repo address
    kwickwrapped.png             the picture on the plugin's tile

Jellyfin downloads these from a web address, so they have to be put online afterwards.
Say where in config.json:

    "plugin_repo_url": "https://example.com/kwickwrapped"     (no slash on the end)

and the zip's address inside manifest.json becomes <that>/kwickwrapped_<version>.zip.
In Jellyfin: Dashboard > Plugins > Repositories > add  <that>/manifest.json

If you host it on GitHub instead, set  "github_repo": "you/your-fork"  and this also writes
the manifest.json at the top of the repository, pointing at the zip as a file attached to the
release tagged v<version>. Commit that manifest.json and attach the zip to that release.

Needs Microsoft's .NET 10 SDK (Jellyfin 12 runs on .NET 10). The "dotnet" already on this
computer is used if it has one; otherwise a private copy in a folder named .dotnet10 in your
home folder is looked for.

    python build_plugin.py
"""

import datetime as dt
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
PROJECT = ROOT / "plugin" / "Jellyfin.Plugin.KwickWrapped"
REPO = ROOT / "plugin" / "repo"
ART = ROOT / "plugin" / "art"
PUBLIC_MANIFEST = ROOT / "manifest.json"
GUID = "5d1f6c1e-9a47-4c3b-8e2a-7b0d4f3a9c21"
# The Jellyfin version the plugin is built against (the csproj's package version) and
# the oldest server it will load on. Jellyfin loads it on that version and anything newer.
TARGET_ABI = "12.4.0.0"
PRIVATE_DOTNET = Path.home() / ".dotnet10" / ("dotnet.exe" if os.name == "nt" else "dotnet")
# The picture on the plugin's tile in Jellyfin's dashboard. Kept in plugin/art/ and copied
# beside the zip. Jellyfin fetches it when a version is installed.
TILE_PICTURE = "kwickwrapped.png"
# The first version published for everyone. Older ones stay out of the GitHub list.
FIRST_PUBLIC = (1, 1, 0, 0)
# What each version changed, shown in Jellyfin's catalogue. Add a line when the version goes up.
CHANGELOG = {
    "1.0.0.0": "First release.",
    "1.0.1.0": "Save Picture sits on its own row under Back and Next. The home-screen button wears the "
               "KwickWrapped colours and shrinks instead of going away, so members can always come back. "
               "Added the plugin picture.",
    "1.1.0.0": "KwickWrapped on TVs: upload the recap videos the tool makes and switch on Show It On "
               "TVs, and members find a library with one video that plays each of them their own year. "
               "Share Your Wrapped: a Share button beside Save Picture (phone share sheet, copy the "
               "picture, your Discord, Telegram and forum, Facebook, X, WhatsApp, Reddit). The community "
               "links, the name and the site can be set on the plugin's page or carried in the data file. "
               "Counts who has opened their Wrapped, how far they got and who saved or shared it (never "
               "what anyone watched).",
    "1.2.0.0": "Nothing else needed: the plugin now counts what members watch by itself and works each "
               "member's year out on the server. Install it, press Work It Out Now on its page and switch "
               "the button on. For the part of the year before it was installed it reads the Playback "
               "Reporting plugin's record if you have one, else Jellyfin's own memory of what each member "
               "last played. It works the year out again each night in December and January. Uploading a "
               "file made from Tracearr still works exactly as before.",
    "1.2.1.0": "A fuller first year for servers that run Playback Reporting. That plugin keeps only "
               "three months unless told otherwise, so its record usually starts part-way through the "
               "year. The months before it starts are now filled in from Jellyfin's own memory of what "
               "each member last played, instead of being left out. Press Look At The Past Again on the "
               "plugin's page to have it done. Tested against a record written by Playback Reporting itself.",
    "1.2.2.0": "The plugin's page now says who made it, with a link to the Kwickflix store. Nothing else "
               "changes: no new settings, and nothing members see is different.",
    "1.3.0.0": "The server now makes the TV recap videos itself: tick Show It On TVs and every member's "
               "video is made in the background with Jellyfin's own video tool and kept up to date, with "
               "nothing to upload (videos made on a PC can still be uploaded). New Room On The Server "
               "section: see how much each year takes and delete a year's videos, or everything kept for "
               "that year. The home-screen button opens the Wrapped over a blurred Jellyfin instead of "
               "leaving it. The plugin's page shows which data file is uploaded and warns when it is for "
               "an older year.",
}
PACKAGE = {
    "guid": GUID,
    "name": "KwickWrapped",
    "description": "Shows each member their year in review inside Jellyfin: hours watched, top shows and movies, "
                   "biggest binge day, longest streak and how they rank. On TVs it is a video that plays each "
                   "member their own year.",
    "overview": "Each member's year in review.",
    "owner": "Kwickflix",
    "category": "General",
}


def number(version):
    return tuple(int(n) for n in str(version).split("."))


def has_sdk10(dotnet, env):
    try:
        sdks = subprocess.run([str(dotnet), "--list-sdks"], capture_output=True, text=True, env=env).stdout
    except OSError:
        return False, ""
    return bool(re.search(r"^1\d\.", sdks, re.M)), sdks


def find_dotnet():
    """The dotnet that has a .NET 10 SDK: the computer's own one if it has it, else the one in
    .dotnet10. Returns (path, environment) or (None, what is installed)."""
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    seen = ""
    on_path = shutil.which("dotnet")
    if on_path:
        ok, seen = has_sdk10(on_path, env)
        if ok:
            return on_path, env
    if PRIVATE_DOTNET.exists():
        private = dict(env, DOTNET_ROOT=str(PRIVATE_DOTNET.parent), DOTNET_MULTILEVEL_LOOKUP="0")
        ok, mine = has_sdk10(PRIVATE_DOTNET, private)
        if ok:
            return str(PRIVATE_DOTNET), private
        seen += mine
    return None, seen


def earlier(manifest, version, keep):
    """The versions an existing manifest lists, other than the one being built, that `keep` allows."""
    try:
        old = json.loads(manifest.read_text(encoding="utf-8"))[0]["versions"]
    except (OSError, ValueError, LookupError, TypeError):
        return []
    return [v for v in old if v.get("version") != version and keep(v)]


def zip_matches(v):
    """True when the zip a manifest entry names is still in plugin/repo/ and is the same file."""
    name = str(v.get("sourceUrl", "")).rsplit("/", 1)[-1]
    return bool(name) and (REPO / name).is_file() and hashlib.md5((REPO / name).read_bytes()).hexdigest() == v.get("checksum")


def write_manifest(path, entry, others, picture_url):
    versions = sorted([entry] + others, key=lambda v: number(v["version"]), reverse=True)
    package = dict(PACKAGE, versions=versions)
    if picture_url:
        package["imageUrl"] = picture_url
    path.write_text(json.dumps([package], indent=2) + "\n", encoding="utf-8")
    return versions


def main():
    dotnet, env = find_dotnet()
    if not dotnet:
        print("The plugin needs the .NET 10 SDK. Installed on this computer:")
        print("  " + (env.strip().replace("\n", "\n  ") or "(none)"))
        return 1
    config = kww_config.load()

    # the cards first, so the plugin always carries the current ones
    import stage
    stage.main()

    csproj = (PROJECT / "Jellyfin.Plugin.KwickWrapped.csproj").read_text(encoding="utf-8")
    version = re.search(r"<AssemblyVersion>([\d.]+)</AssemblyVersion>", csproj).group(1)
    out = PROJECT / "bin" / "Release" / "net10.0"
    run = subprocess.run([dotnet, "build", str(PROJECT), "-c", "Release", "--nologo"],
                         capture_output=True, text=True, env=env)
    print(run.stdout[-3000:])
    if run.returncode != 0:
        print(run.stderr[-2000:])
        print("BUILD FAILED")
        return 1
    dll = out / "Jellyfin.Plugin.KwickWrapped.dll"
    if not dll.exists():
        print(f"Build said OK but {dll} is missing.")
        return 1

    REPO.mkdir(parents=True, exist_ok=True)
    if (ART / TILE_PICTURE).is_file():
        shutil.copyfile(ART / TILE_PICTURE, REPO / TILE_PICTURE)
    zip_name = f"kwickwrapped_{version}.zip"
    zip_path = REPO / zip_name
    # A fixed date inside the zip, so building the same code twice gives the same file and checksum.
    inside = zipfile.ZipInfo(dll.name, date_time=(2026, 1, 1, 0, 0, 0))
    inside.compress_type = zipfile.ZIP_DEFLATED
    inside.external_attr = 0o644 << 16
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr(inside, dll.read_bytes())
    md5 = hashlib.md5(zip_path.read_bytes()).hexdigest()
    stamp = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    def entry(url):
        return {"version": version, "changelog": CHANGELOG.get(version, "Update."), "targetAbi": TARGET_ABI,
                "sourceUrl": url, "checksum": md5, "timestamp": stamp}

    print(f"Built {zip_name} ({zip_path.stat().st_size / 1024:.0f} KB), checksum {md5}")
    has_picture = (REPO / TILE_PICTURE).is_file()

    # 1. A repo you host yourself (plugin_repo_url). Earlier versions stay listed as long as their
    #    zip is still in plugin/repo/ and unchanged, so the list never points at a zip that is gone.
    base = str(config.get("plugin_repo_url") or "").strip().rstrip("/")
    home = base or "https://SET-plugin_repo_url-IN-config.json"
    versions = write_manifest(REPO / "manifest.json", entry(f"{home}/{zip_name}"),
                              earlier(REPO / "manifest.json", version, zip_matches),
                              f"{home}/{TILE_PICTURE}" if has_picture else None)
    print("plugin/repo/manifest.json lists: " + ", ".join(v["version"] for v in versions)
          + ("" if base else "   (plugin_repo_url is not set in config.json, so it points nowhere real)"))

    # 2. The list at the top of the GitHub repository (github_repo), zip attached to the release.
    github = str(config.get("github_repo") or "").strip().strip("/")
    if github:
        release = f"https://github.com/{github}/releases/download"
        raw = f"https://raw.githubusercontent.com/{github}/main"
        versions = write_manifest(PUBLIC_MANIFEST, entry(f"{release}/v{version}/{zip_name}"),
                                  earlier(PUBLIC_MANIFEST, version, lambda v: number(v["version"]) >= FIRST_PUBLIC),
                                  f"{raw}/plugin/art/{TILE_PICTURE}" if (ART / TILE_PICTURE).is_file() else None)
        print("manifest.json (GitHub) lists: " + ", ".join(v["version"] for v in versions)
              + f"   -> attach {zip_name} to the release tagged v{version}")
    print(f"Repo files are in {REPO}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

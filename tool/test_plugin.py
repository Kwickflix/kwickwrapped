"""KwickWrapped - run the built Jellyfin plugin on the test bench.

The bench (plugin/TestBench) is a small real web server that runs on this computer only, for
a few seconds, and loads the built plugin the way Jellyfin does. It checks the data store,
the home-button page change, the plugin's web addresses, who is allowed to see what, the
counts, the share links, the TV recap's upload door, the recap videos the plugin makes itself
(a few real ones, when ffmpeg is found) and deleting a year. It is NOT Jellyfin: it cannot tell
you that Jellyfin itself loads the plugin, signs members in, shows the button on its real
home screen or plays the TV video.

It uses your own data file in out/ if there is one, else the made-up one in sample/. Its
copy goes in a temporary folder that is deleted at the end, and it never prints an account
name.

    python build_plugin.py      (first: the bench tests what that built)
    python test_plugin.py
    python test_plugin.py --sample    (use the made-up data even if you have your own)
"""

import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import build_plugin

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
BENCH = ROOT / "plugin" / "TestBench"
PLUGIN_DLL = build_plugin.PROJECT / "bin" / "Release" / "net10.0" / "Jellyfin.Plugin.KwickWrapped.dll"
SAMPLE = ROOT / "sample" / "kwickwrapped-sample.json"


def main(argv):
    dotnet, env = build_plugin.find_dotnet()
    if not dotnet:
        print("The test bench needs the .NET 10 SDK, the same as the plugin build.")
        return 1
    if not PLUGIN_DLL.exists():
        print("Build the plugin first:  python build_plugin.py")
        return 1
    own = [] if "--sample" in argv else sorted((ROOT / "out").glob("kwickwrapped-*-jellyfin.json"))
    data = own[-1] if own else SAMPLE
    if not data.exists():
        print("There is no data file in out/ and no sample/kwickwrapped-sample.json. Run make_sample.py.")
        return 1
    print("data file: " + ("your own, from out/" if own else "the made-up sample"))

    run = subprocess.run([dotnet, "build", str(BENCH), "-c", "Release", "--nologo"], capture_output=True, text=True, env=env)
    if run.returncode != 0:
        print(run.stdout[-3000:])
        print("The test bench itself did not build.")
        return 1

    work = Path(tempfile.mkdtemp(prefix="kww-bench-"))
    try:
        harness = BENCH / "bin" / "Release" / "net10.0" / "harness.dll"
        same = same_plays(work, None if not own else data)
        # The bench makes a few real recap videos when it can find ffmpeg (as Jellyfin's own
        # would be found on a server): on the PATH, or wherever KWW_FFMPEG says.
        env = dict(env or os.environ)
        ffmpeg = env.get("KWW_FFMPEG") or shutil.which("ffmpeg")
        if ffmpeg:
            env["KWW_FFMPEG"] = str(Path(ffmpeg).resolve())
        done = subprocess.run([dotnet, str(harness), str(data), str(work), str(ROOT / "web")] + ([str(same)] if same else []), env=env)
        return done.returncode
    finally:
        shutil.rmtree(work, ignore_errors=True)


def same_plays(work, own_data):
    """One year of plays written out for the plugin's own builder, with what the tool makes of the
    same plays (see parity.py), so the bench can check the two agree. Your own plays when your own
    data file is being used and its year is in cache/, else the made-up ones. The folder is inside
    the temporary work folder, which is deleted at the end."""
    import compute
    import kww_config
    import make_sample
    import parity

    folder = work / "same-plays"
    folder.mkdir()
    real_cache = compute.CACHE
    try:
        if own_data is not None:
            year = int(own_data.name.split("-")[1])
            settings = kww_config.load()
            try:
                server = compute.pick_server(year, [], settings)
            except SystemExit:
                server = None
            if server and parity.case(year, server, settings, folder):
                print("same-answer check: your own plays from cache/")
                return folder
        cache = work / "made-up-cache"
        cache.mkdir()
        make_sample.write_cache(2026, cache)
        compute.CACHE = cache
        parity.case(2026, "Jellyfin", dict(kww_config.DEFAULTS), folder)
        print("same-answer check: the made-up plays")
        return folder
    finally:
        compute.CACHE = real_cache


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

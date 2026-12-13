"""KwickWrapped - copy the cards to the places that show them.

The cards (web/kwickwrapped.js and web/kwickwrapped.css) are written ONCE, in web/.
This copies them into the plugin (plugin/Jellyfin.Plugin.KwickWrapped/Web/, where the build
picks them up) and into any other folder named in config.json:

    "extra_card_folders": ["C:/path/to/my-site/assets"]

Run it after any change to the cards (build_plugin.py runs it for you). It only copies;
it uploads nothing.

    python stage.py
"""

import shutil
import sys
from pathlib import Path

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
FILES = ("kwickwrapped.js", "kwickwrapped.css")
PLUGIN_WEB = ROOT / "plugin" / "Jellyfin.Plugin.KwickWrapped" / "Web"


def main():
    targets = [PLUGIN_WEB]
    for extra in kww_config.load().get("extra_card_folders") or []:
        path = Path(str(extra))
        targets.append(path if path.is_absolute() else (ROOT / path).resolve())
    for target in targets:
        if not target.parent.exists():
            print(f"skipped (folder not there): {target}")
            continue
        target.mkdir(parents=True, exist_ok=True)
        for name in FILES:
            shutil.copyfile(ROOT / "web" / name, target / name)
        print(f"copied {len(FILES)} files to {target}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

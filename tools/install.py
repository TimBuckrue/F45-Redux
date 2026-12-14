"""Install Friendly 45 Range into a RETUBED install and extract the level from your own H3VR.

    <RETUBED>\\app\\python\\python.exe install.py --retubed <RETUBED folder> [--h3vr <H3VR folder>] [--no-extract]

Copies the plugin (Friendly45Range.dll), its shader bundle (friendly45_shaders.bundle, when present), this tools folder,
and the README into
<RETUBED>\\recompdata\\mods\\BepInEx\\plugins\\Friendly45Range, then runs the extractor so the cache lands in that
folder's "cache" subfolder (where the plugin looks for it). Mods must be on in the launcher's Options, and the game
started once with them on, so that BepInEx is in place. Writes nothing else: in particular your grip settings,
Friendly45Range.grips.json in that folder, are never replaced or removed (the plugin writes it on the first level load).
"""
import argparse
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
GRIPS = "Friendly45Range.grips.json"     # the player's own settings: never copied over, never deleted


def find_file(name):
    for p in (os.path.join(ROOT, name), os.path.join(ROOT, "build", name)):
        if os.path.isfile(p):
            return p
    return None


def find_dll():
    return find_file("Friendly45Range.dll")


BUNDLE = "friendly45_shaders.bundle"     # the mod's own shaders (real-time shadows, ambient occlusion); optional


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--retubed", required=True, help="the RETUBED folder (the one with recompdata in it)")
    ap.add_argument("--h3vr", help="the H3VR folder, if Steam lookup does not find it")
    ap.add_argument("--no-extract", action="store_true", help="only copy the files")
    a = ap.parse_args()
    bep = os.path.join(os.path.abspath(a.retubed), "recompdata", "mods", "BepInEx")
    if not os.path.isfile(os.path.join(bep, "core", "BepInEx.dll")):
        print(f"No BepInEx at {bep}.\nTurn mods on in RETUBED's launcher (Options), start the game once, then run this again.")
        return 2
    dll = find_dll()
    if dll is None:
        print("Friendly45Range.dll not found next to this folder (or in build\\); build it first (tools\\build.py).")
        return 2
    dest = os.path.join(bep, "plugins", "Friendly45Range")
    os.makedirs(dest, exist_ok=True)
    shutil.copy2(dll, os.path.join(dest, "Friendly45Range.dll"))
    bundle = find_file(BUNDLE)
    if bundle:
        shutil.copy2(bundle, os.path.join(dest, BUNDLE))
        print(f"shader bundle installed: {BUNDLE} (real-time shadows and ambient occlusion)")
    else:
        print(f"no {BUNDLE} next to this folder: Shadow Quality and Ambient Occlusion stay dimmed in the game")
    if os.path.isfile(os.path.join(ROOT, "README.md")):
        shutil.copy2(os.path.join(ROOT, "README.md"), os.path.join(dest, "README.md"))
    tdest = os.path.join(dest, "tools")
    if os.path.normcase(os.path.abspath(tdest)) != os.path.normcase(HERE):
        if os.path.isdir(tdest):
            shutil.rmtree(tdest)
        shutil.copytree(HERE, tdest, ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    print(f"plugin installed: {dest}")
    grips = os.path.join(dest, GRIPS)
    if os.path.isfile(grips):
        print(f"your grip settings were kept: {grips}")
    if a.no_extract:
        print("extractor not run (--no-extract); run tools\\extract_friendly45.py from that folder to make the cache")
        return 0
    cmd = [sys.executable, os.path.join(tdest, "extract_friendly45.py"), "--out", os.path.join(dest, "cache")]
    if a.h3vr:
        cmd += ["--h3vr", a.h3vr]
    print("extracting from your H3VR install (about a minute):")
    return subprocess.call(cmd)


if __name__ == "__main__":
    sys.exit(main())

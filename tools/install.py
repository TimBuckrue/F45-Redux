"""For developers: install a build of Friendly 45 Range into a RETUBED install by hand. Players use the zip
(tools\\package.py) on RETUBED's Mods page instead.

    python install.py --retubed <RETUBED folder> [--release] [--extract [--h3vr <H3VR folder>]]
    python install.py --retubed <RETUBED folder> --move-cache

Copies the plugin (build\\Friendly45Range.dll, or build\\release with --release), its shader bundle, the extractor, and
the README into <RETUBED>\\recompdata\\mods\\BepInEx\\plugins\\Friendly45Range. Since 4.0 the cache is in
BepInEx\\cache\\Friendly45Range, outside the plugin's folder: a cache that a 3.x install left in
plugins\\Friendly45Range\\cache is moved there first. The game makes the cache itself on its next start. --extract makes
it now instead (run this with RETUBED's Python, <RETUBED>\\app\\python\\python.exe).

--move-cache only moves a 3.x cache to the new place. Do this before installing the zip on the Mods page over a copy
installed by hand: the Mods page deletes the old plugin folder, and the cache in it with it.
"""
import argparse
import glob
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
DLL = "Friendly45Range.dll"
BUNDLE = "friendly45_shaders.bundle"     # the mod's own shaders (real-time shadows, ambient occlusion)
FOLDER = "Friendly45Range"


def move_cache(bep):
    """a 3.x cache (plugins\\Friendly45Range\\cache) to BepInEx\\cache\\Friendly45Range, unless one is there"""
    old = os.path.join(bep, "plugins", FOLDER, "cache")
    new = os.path.join(bep, "cache", FOLDER)
    if not os.path.isfile(os.path.join(old, "manifest.json")):
        return None
    if os.path.isfile(os.path.join(new, "manifest.json")):
        print(f"a cache is already in {new}: the old one in {old} is left as it is (delete it when you like)")
        return None
    if os.path.isdir(new) and os.listdir(new):
        print(f"{new} holds other files: the old cache stays in {old}")
        return None
    os.makedirs(os.path.dirname(new), exist_ok=True)
    if os.path.isdir(new):
        os.rmdir(new)
    shutil.move(old, new)
    print(f"cache moved: {old} -> {new}")
    return new


def other_copies(bep):
    """plugin folders other than ours with this plugin's DLL in them (a copy installed from the Mods page)"""
    out = []
    for d in glob.glob(os.path.join(bep, "plugins", "*")):
        if os.path.basename(d).lower() != FOLDER.lower() and os.path.isfile(os.path.join(d, DLL)):
            out.append(d)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--retubed", required=True, help="the RETUBED folder (the one with recompdata in it)")
    ap.add_argument("--release", action="store_true", help="install the release build (build\\release)")
    ap.add_argument("--extract", action="store_true", help="make the cache now instead of at the game's next start")
    ap.add_argument("--h3vr", help="with --extract: the H3VR folder, if Steam lookup does not find it")
    ap.add_argument("--move-cache", action="store_true", help="only move a 3.x cache to BepInEx\\cache\\Friendly45Range")
    a = ap.parse_args()
    bep = os.path.join(os.path.abspath(a.retubed), "recompdata", "mods", "BepInEx")
    if not os.path.isfile(os.path.join(bep, "core", "BepInEx.dll")):
        print(f"No BepInEx at {bep}.\nTurn mods on in RETUBED's Mods page, then run this again.")
        return 2
    if a.move_cache:
        if move_cache(bep) is None:
            print("no cache was moved")
        return 0
    others = other_copies(bep)
    if others:
        print("Friendly 45 Range is also installed from the Mods page (" + ", ".join(others) + ").\n"
              "Remove it there first: BepInEx loads only one copy.")
        return 2
    dll = os.path.join(ROOT, "build", "release" if a.release else "", DLL)
    if not os.path.isfile(dll):
        print(f"{dll} not found: build it first (tools\\build.py{' --release' if a.release else ''}).")
        return 2
    move_cache(bep)
    dest = os.path.join(bep, "plugins", FOLDER)
    os.makedirs(dest, exist_ok=True)
    shutil.copy2(dll, os.path.join(dest, DLL))
    bundle = os.path.join(ROOT, "build", BUNDLE)
    if os.path.isfile(bundle):
        shutil.copy2(bundle, os.path.join(dest, BUNDLE))
        print(f"shader bundle installed: {BUNDLE} (real-time shadows and ambient occlusion)")
    else:
        print(f"no {bundle}: Shadow Quality and Ambient Occlusion stay dimmed in the game")
    shutil.copy2(os.path.join(ROOT, "README.md"), os.path.join(dest, "README.md"))
    tdest = os.path.join(dest, "tools")
    if os.path.isdir(tdest):
        shutil.rmtree(tdest)
    os.makedirs(os.path.join(tdest, "f45x"))
    shutil.copy2(os.path.join(HERE, "extract_friendly45.py"), tdest)
    for p in glob.glob(os.path.join(HERE, "f45x", "*.py")):
        shutil.copy2(p, os.path.join(tdest, "f45x"))
    print(f"plugin installed: {dest}")
    if not a.extract:
        print("the game makes the cache on its next start if it needs one (see BepInEx\\LogOutput.log)")
        return 0
    cmd = [sys.executable, "-E", "-s", os.path.join(tdest, "extract_friendly45.py"), "--out", os.path.join(bep, "cache", FOLDER)]
    if a.h3vr:
        cmd += ["--h3vr", a.h3vr]
    print("extracting from your H3VR install (about a minute and a half):")
    return subprocess.call(cmd)


if __name__ == "__main__":
    sys.exit(main())

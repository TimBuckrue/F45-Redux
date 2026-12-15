"""For developers: install a build of F45-Redux into a RETUBED install by hand. Players use the zip
(tools\\package.py) on RETUBED's Mods page instead.

    python install.py --retubed <RETUBED folder> [--release] [--extract [--h3vr <H3VR folder>]]
    python install.py --retubed <RETUBED folder> --move-cache

Copies the plugin (build\\F45Redux.dll, or build\\release with --release), its shader bundle, the extractor, and the
README into <RETUBED>\\recompdata\\mods\\BepInEx\\plugins\\F45Redux. The cache is in BepInEx\\cache\\F45Redux, outside
the plugin's folder. A cache of the mod's old name is moved there first: BepInEx\\cache\\Friendly45Range (4.0 and 4.1),
or plugins\\Friendly45Range\\cache (3.x, installed by hand). The game makes the cache itself on its next start if it
needs one. --extract makes it now instead (run this with RETUBED's Python, <RETUBED>\\app\\python\\python.exe).

--move-cache only moves an old cache to the new place. Do this before removing a 3.x copy installed by hand: removing
it deletes its plugin folder, and the cache in it with it.

Up to 4.1 the mod was Friendly 45 Range (Friendly45Range.dll, another plugin GUID). BepInEx would load an old copy next
to this one, so this refuses while one is in BepInEx\\plugins. Remove it on the Mods page first.
"""
import argparse
import glob
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
DLL = "F45Redux.dll"
BUNDLE = "f45redux_shaders.bundle"       # the mod's own shaders (real-time shadows, ambient occlusion)
FOLDER = "F45Redux"                      # the plugin folder of a copy installed by hand, and the cache's folder
EXTRACTOR = "extract_f45.py"
OLD_DLL = "Friendly45Range.dll"          # the mod's old name (up to 4.1)
OLD_FOLDER = "Friendly45Range"


def _is_cache(d):
    return os.path.isfile(os.path.join(d, "manifest.json"))


def move_cache(bep):
    """an old cache to BepInEx\\cache\\F45Redux, unless one is there: BepInEx\\cache\\Friendly45Range (4.0, 4.1, with its
    kept log; its lock file is deleted), or plugins\\Friendly45Range\\cache (3.x). The new place or None."""
    new = os.path.join(bep, "cache", FOLDER)
    olds = [os.path.join(bep, "cache", OLD_FOLDER), os.path.join(bep, "plugins", OLD_FOLDER, "cache")]
    old = next((d for d in olds if _is_cache(d)), None)
    if old is None:
        return None
    if _is_cache(new):
        print(f"a cache is already in {new}: the old one in {old} is left as it is (delete it when you like)")
        return None
    if os.path.isdir(new) and os.listdir(new):
        print(f"{new} holds other files: the old cache stays in {old}")
        return None
    os.makedirs(os.path.dirname(new), exist_ok=True)
    if os.path.isdir(new):
        os.rmdir(new)
    shutil.move(old, new)
    if old == olds[0]:
        if os.path.isfile(old + ".extract_log.txt") and not os.path.exists(new + ".extract_log.txt"):
            os.replace(old + ".extract_log.txt", new + ".extract_log.txt")
        try:
            os.remove(old + ".lock")
        except OSError:
            pass
    print(f"cache moved: {old} -> {new}")
    return new


def other_copies(bep):
    """what BepInEx would load besides our own folder: this plugin's DLL in another plugin folder (a copy installed from
    the Mods page), and any copy of the mod under its old name"""
    out = []
    for d in glob.glob(os.path.join(bep, "plugins", "*")):
        if os.path.basename(d).lower() != FOLDER.lower() and os.path.isfile(os.path.join(d, DLL)):
            out.append(d)
    for p in glob.glob(os.path.join(bep, "plugins", "**", OLD_DLL), recursive=True):
        out.append(os.path.dirname(p))
    return sorted(set(out))


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--retubed", required=True, help="the RETUBED folder (the one with recompdata in it)")
    ap.add_argument("--release", action="store_true", help="install the release build (build\\release)")
    ap.add_argument("--extract", action="store_true", help="make the cache now instead of at the game's next start")
    ap.add_argument("--h3vr", help="with --extract: the H3VR folder, if Steam lookup does not find it")
    ap.add_argument("--move-cache", action="store_true", help="only move an old cache to BepInEx\\cache\\F45Redux")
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
        print("Another copy of the mod is installed (" + ", ".join(others) + "). It is F45-Redux from the Mods page, or "
              "Friendly 45 Range, the mod's old name.\nRemove it on the Mods page first. BepInEx would load both. "
              "For a 3.x copy installed by hand, run this with --move-cache first to keep the cache in its folder.")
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
    shutil.copy2(os.path.join(HERE, EXTRACTOR), tdest)
    for p in glob.glob(os.path.join(HERE, "f45x", "*.py")):
        shutil.copy2(p, os.path.join(tdest, "f45x"))
    print(f"plugin installed: {dest}")
    if not a.extract:
        print("the game makes the cache on its next start if it needs one (see BepInEx\\LogOutput.log)")
        return 0
    cmd = [sys.executable, "-E", "-s", os.path.join(tdest, EXTRACTOR), "--out", os.path.join(bep, "cache", FOLDER)]
    if a.h3vr:
        cmd += ["--h3vr", a.h3vr]
    print("extracting from your H3VR install (about a minute and a half):")
    return subprocess.call(cmd)


if __name__ == "__main__":
    sys.exit(main())

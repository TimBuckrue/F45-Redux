"""Compile the F45-Redux plugin (src\\*.cs) into F45Redux.dll with RETUBED's bundled compiler, against a
game's managed assemblies and BepInEx - the same way RETUBED builds its own test plugin (recomp/player/build_modtest.py).

    python build.py --game <RETUBED game folder, or its RETUBED_Data\\Managed> --bepinex <BepInEx folder>
                    --roslyn <folder with csc.dll> --dotnet <dotnet.exe> [--release] [--out <dir>]

The developer build goes to build\\F45Redux.dll. --release makes the players' build in build\\release: it defines
RELEASE and leaves out the self-test and benchmark (src\\Autotest*.cs). tools\\package.py zips the release build.

In a RETUBED release: --game <release>\\recompdata\\game, --bepinex <release>\\recompdata\\mods\\BepInEx,
--roslyn <release>\\app\\tools\\roslyn, --dotnet <release>\\app\\dotnet\\dotnet.exe.
References: every managed DLL of the game's Managed folder (its own mscorlib: -nostdlib), BepInEx.dll and 0Harmony.dll.
The built-in hand poses (poses\\*.json, every file there) are embedded in the DLL as resources poses/<file>.json, in
both builds. Each is checked first, as the plugin reads it (format 1, a hand, a hold, known bones, unit rotations); a
bad one stops the build.
Exit status 0 only when there are no errors; warnings are printed and counted.
"""
import argparse
import glob
import json
import math
import os
import re
import struct
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.normpath(os.path.join(HERE, "..", "src"))
POSES = os.path.normpath(os.path.join(HERE, "..", "poses"))
NAME = "F45Redux"

# HandPoseFile.BoneNames: the 26 bones in the game's order (the wrist is set by "hold", not in "bones")
BONES = ["Palm", "Wrist", "ThumbMetacarpal", "ThumbProximal", "ThumbDistal", "ThumbTip",
         "IndexMetacarpal", "IndexProximal", "IndexIntermediate", "IndexDistal", "IndexTip",
         "MiddleMetacarpal", "MiddleProximal", "MiddleIntermediate", "MiddleDistal", "MiddleTip",
         "RingMetacarpal", "RingProximal", "RingIntermediate", "RingDistal", "RingTip",
         "LittleMetacarpal", "LittleProximal", "LittleIntermediate", "LittleDistal", "LittleTip"]
# the names the plugin reads: <prop or light id>_Body, _Rim, or _Grip (docs\DEVELOPING.md, "Hand pose files")
POSE_NAME = re.compile(r"^[A-Za-z0-9]+_(Body|Rim|Grip)\.json$")


def _nums(o, k, n):
    v = o.get(k) if isinstance(o, dict) else None
    if not isinstance(v, list) or len(v) != n or not all(isinstance(x, (int, float)) and not isinstance(x, bool) and math.isfinite(x) for x in v):
        raise ValueError(f'"{k}" must be {n} numbers')
    return v


def _quat(o, k):
    q = _nums(o, k, 4)
    n = math.sqrt(sum(x * x for x in q))
    if abs(n - 1) > 1e-3:
        raise ValueError(f'"{k}" is not a unit rotation (length {n:.6f})')


def _vec(o, k, limit):
    if any(abs(x) > limit for x in _nums(o, k, 3)):
        raise ValueError(f'"{k}" is more than {limit} m away')


def check_pose(path):
    """None for a good built-in pose file, else the reason (HandPoseFile.TryParse's rules, rotations unit length)"""
    name = os.path.basename(path)
    if not POSE_NAME.match(name):
        return "the name is not <id>_Body.json, <id>_Rim.json, or <id>_Grip.json, so the plugin would never use it"
    try:
        with open(path, encoding="utf-8") as f:
            d = json.load(f)
    except (OSError, ValueError) as e:
        return f"not valid JSON: {e}"
    if not isinstance(d, dict) or d.get("format") != 1:
        return '"format" must be 1'
    hands = [h for h in ("right", "left") if d.get(h) is not None]
    if not hands:
        return 'neither "right" nor "left"'
    for h in hands:
        try:
            hand = d[h]
            if not isinstance(hand, dict) or not isinstance(hand.get("hold"), dict):
                raise ValueError('"hold" is missing')
            _vec(hand["hold"], "position", 2.0)
            _quat(hand["hold"], "rotation")
            bones = hand.get("bones") or {}
            if not isinstance(bones, dict):
                raise ValueError('"bones" must be an object')
            for b, v in bones.items():
                if b.lower() not in (x.lower() for x in BONES):
                    raise ValueError(f'unknown bone "{b}"')
                if b.lower() == "wrist":
                    raise ValueError('the wrist is set by "hold", not in "bones"')
                if not isinstance(v, dict):
                    raise ValueError(f"{b} must be an object")
                _quat(v, "rotation")
                if "position" in v:
                    _vec(v, "position", 0.5)
        except ValueError as e:
            return f"{h} hand: {e}"
    return None


def poses():
    """[(path, resource name)] of the built-in poses; exits with the reasons when one is bad"""
    files = sorted(glob.glob(os.path.join(POSES, "*.json")))
    bad = [(p, check_pose(p)) for p in files]
    bad = [(p, why) for p, why in bad if why]
    if bad:
        for p, why in bad:
            print(f"poses\\{os.path.basename(p)}: {why}")
        sys.exit(f"{NAME}: {len(bad)} bad built-in pose file(s), not built")
    return [(p, "poses/" + os.path.basename(p)) for p in files]


def is_managed(path):
    """a PE file with a CLI (.NET) header"""
    try:
        with open(path, "rb") as f:
            d = f.read(4096)
        if d[:2] != b"MZ":
            return False
        pe = struct.unpack_from("<I", d, 0x3C)[0]
        if d[pe:pe + 4] != b"PE\0\0":
            return False
        opt = pe + 24
        magic = struct.unpack_from("<H", d, opt)[0]
        dd = opt + (96 if magic == 0x10B else 112)
        rva, size = struct.unpack_from("<II", d, dd + 14 * 8)
        return rva != 0 and size != 0
    except (OSError, struct.error):
        return False


def managed_dir(path):
    if os.path.isfile(os.path.join(path, "mscorlib.dll")):
        return os.path.abspath(path)
    found = sorted(glob.glob(os.path.join(path, "*_Data", "Managed")))
    if found and os.path.isfile(os.path.join(found[0], "mscorlib.dll")):
        return os.path.abspath(found[0])
    sys.exit(f"{path}: no Managed folder with mscorlib.dll (give the game folder or its *_Data\\Managed)")


def core_dir(path):
    for d in (os.path.join(path, "core"), os.path.join(path, "BepInEx", "core"), path):
        if os.path.isfile(os.path.join(d, "BepInEx.dll")) and os.path.isfile(os.path.join(d, "0Harmony.dll")):
            return os.path.abspath(d)
    sys.exit(f"{path}: no BepInEx core folder (BepInEx.dll, 0Harmony.dll) in it")


def find_csc(root):
    if os.path.isfile(root) and root.endswith("csc.dll"):
        return root
    for pat in ("csc.dll", "*/csc.dll", "*/*/csc.dll", "*/*/*/csc.dll", "*/*/*/*/csc.dll"):
        hits = sorted(glob.glob(os.path.join(root, pat)))
        if hits:
            return hits[0]
    sys.exit(f"{root}: no csc.dll below it")


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--game", required=True)
    ap.add_argument("--bepinex", required=True)
    ap.add_argument("--roslyn", required=True)
    ap.add_argument("--dotnet", default="dotnet")
    ap.add_argument("--out", help="default: build, or build\\release with --release")
    ap.add_argument("--release", action="store_true",
                    help="the players' build: defines RELEASE and leaves out the self-test and benchmark (src\\Autotest*.cs)")
    a = ap.parse_args(argv)
    if not a.out:
        a.out = os.path.normpath(os.path.join(HERE, "..", "build", "release" if a.release else ""))
    managed, core = managed_dir(a.game), core_dir(a.bepinex)
    refs = [f for f in sorted(glob.glob(os.path.join(managed, "*.dll"))) if is_managed(f)]
    refs += [os.path.join(core, "BepInEx.dll"), os.path.join(core, "0Harmony.dll")]
    sources = sorted(glob.glob(os.path.join(SRC, "*.cs")))
    if a.release:
        sources = [s for s in sources if not os.path.basename(s).startswith("Autotest")]
    res = poses()
    os.makedirs(a.out, exist_ok=True)
    out = os.path.join(os.path.abspath(a.out), NAME + ".dll")
    rsp = os.path.join(a.out, NAME + ".rsp")
    lines = ["-nologo", "-nostdlib+", "-noconfig", "-target:library", "-optimize+", "-deterministic", "-langversion:9.0",
             "-nowarn:CS1701,CS1702", "-warn:4", f'-out:"{out}"'] + (["-define:RELEASE"] if a.release else []) + \
        [f'-r:"{r}"' for r in refs] + [f'-resource:"{p}",{n}' for p, n in res] + [f'"{s}"' for s in sources]
    with open(rsp, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    csc = find_csc(a.roslyn)
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    if a.dotnet != "dotnet":
        env.update(DOTNET_ROOT=os.path.dirname(os.path.abspath(a.dotnet)), DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_ROLL_FORWARD="Major")
    r = subprocess.run([a.dotnet, csc, "-noconfig", "@" + rsp], capture_output=True, encoding="utf-8", errors="replace", env=env)
    text = r.stdout + r.stderr
    errs = [ln for ln in text.splitlines() if ": error " in ln]
    warns = [ln for ln in text.splitlines() if ": warning " in ln]
    for ln in warns:
        print(ln)
    if r.returncode or errs or not os.path.isfile(out):
        print("\n".join(errs[:60]) or text)
        print(f"{NAME}: compile failed ({len(errs)} errors, {len(warns)} warnings)")
        return 1
    print(f"{NAME}: {out} ({os.path.getsize(out):,} bytes); {len(sources)} sources, {len(res)} built-in poses, {len(refs)} references; "
          f"{len(errs)} errors, {len(warns)} warnings")
    return 0


if __name__ == "__main__":
    sys.exit(main())

"""Compile the Friendly 45 Range plugin (src\\*.cs) into Friendly45Range.dll with RETUBED's bundled compiler, against a
game's managed assemblies and BepInEx - the same way RETUBED builds its own test plugin (recomp/player/build_modtest.py).

    python build.py --game <RETUBED game folder, or its RETUBED_Data\\Managed> --bepinex <BepInEx folder>
                    --roslyn <folder with csc.dll> --dotnet <dotnet.exe> [--release] [--out <dir>]

The developer build goes to build\\Friendly45Range.dll. --release makes the players' build in build\\release: it defines
RELEASE and leaves out the self-test and benchmark (src\\Autotest*.cs). tools\\package.py zips the release build.

In a RETUBED release: --game <release>\\recompdata\\game, --bepinex <release>\\recompdata\\mods\\BepInEx,
--roslyn <release>\\app\\tools\\roslyn, --dotnet <release>\\app\\dotnet\\dotnet.exe.
References: every managed DLL of the game's Managed folder (its own mscorlib: -nostdlib), BepInEx.dll and 0Harmony.dll.
Exit status 0 only when there are no errors; warnings are printed and counted.
"""
import argparse
import glob
import os
import struct
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.normpath(os.path.join(HERE, "..", "src"))
NAME = "Friendly45Range"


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
    os.makedirs(a.out, exist_ok=True)
    out = os.path.join(os.path.abspath(a.out), NAME + ".dll")
    rsp = os.path.join(a.out, NAME + ".rsp")
    lines = ["-nologo", "-nostdlib+", "-noconfig", "-target:library", "-optimize+", "-deterministic", "-langversion:9.0",
             "-nowarn:CS1701,CS1702", "-warn:4", f'-out:"{out}"'] + (["-define:RELEASE"] if a.release else []) + \
        [f'-r:"{r}"' for r in refs] + [f'"{s}"' for s in sources]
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
    print(f"{NAME}: {out} ({os.path.getsize(out):,} bytes); {len(sources)} sources, {len(refs)} references; "
          f"{len(errs)} errors, {len(warns)} warnings")
    return 0


if __name__ == "__main__":
    sys.exit(main())

"""Make the players' zip: the file a player drops on RETUBED's Mods page.

    python package.py [--out <folder>]

Takes the release build of the plugin (build\\release\\F45Redux.dll: tools\\build.py --release), the shader bundle
(build\\f45redux_shaders.bundle), the extractor (tools\\extract_f45.py and tools\\f45x\\*.py), and README.md, and
writes dist\\<Author>-F45_Redux-<version>.zip with a manifest.json. The version is Plugin.Version in
src\\Plugin.cs. The zip is the same, byte for byte, for the same files: entries in a fixed order, with fixed dates and
permissions.

Refuses (exit 1) when the DLL is older than any source file, is not a release build, or is not of this version.
Nothing of H3VR is in it: no cache, no analysis files, only this repository's code, the shader bundle, and the README.
"""
import argparse
import glob
import json
import os
import re
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
AUTHOR = "H3VR2"                       # the first part of the zip's name
PACKAGE = "F45_Redux"                  # the zip's name part: no hyphen, because RETUBED's mod manager reads the zip's
                                       # name as Author-Name-Version (modman.THUNDERSTORE_NAME)
NAME = "F45-Redux"                     # the manifest's name: the Mods page shows it (underscores as spaces) and makes
                                       # the folder from it, plugins\H3VR2-F45-Redux
DESCRIPTION = "H3VR's Friendly 45 Range and Spooky 45 Range as sandbox levels, and its Thing Flinger in the Vendo, converted from your own H3VR install."
DLL = "F45Redux.dll"
BUNDLE = "f45redux_shaders.bundle"
STAMP = (2026, 1, 1, 0, 0, 0)         # every entry's date, so that the zip only changes when a file does


def version():
    with open(os.path.join(ROOT, "src", "Plugin.cs"), encoding="utf-8") as f:
        m = re.search(r'const string Version = "(\d+\.\d+\.\d+)"', f.read())
    if not m:
        sys.exit("src\\Plugin.cs: no Version = \"x.y.z\" in it")
    return m.group(1)


def sources():
    """what the DLL is built from: the code and the built-in poses (embedded in it by tools\\build.py)"""
    return sorted(glob.glob(os.path.join(ROOT, "src", "*.cs")) + glob.glob(os.path.join(ROOT, "poses", "*.json")))


def files(build):
    """[(name in the zip, path)], in the zip's order"""
    out = [(DLL, os.path.join(build, "release", DLL)), (BUNDLE, os.path.join(build, BUNDLE)),
           ("README.md", os.path.join(ROOT, "README.md"))]
    for n in ("LICENSE", "LICENSE.md", "LICENSE.txt", "NOTICE", "NOTICE.md", "NOTICE.txt"):
        if os.path.isfile(os.path.join(ROOT, n)):
            out.append((n, os.path.join(ROOT, n)))
    out.append(("tools/extract_f45.py", os.path.join(HERE, "extract_f45.py")))
    for p in sorted(glob.glob(os.path.join(HERE, "f45x", "*.py"))):
        out.append(("tools/f45x/" + os.path.basename(p), p))
    return out


def check(build, ver):
    """why the zip cannot be made, or None"""
    dll = os.path.join(build, "release", DLL)
    if not os.path.isfile(dll):
        return f"no release build at {dll}: run tools\\build.py --release first"
    newest = max(sources(), key=os.path.getmtime)
    if os.path.getmtime(dll) < os.path.getmtime(newest):
        return f"{dll} is older than {os.path.relpath(newest, ROOT)}: build it again (tools\\build.py --release)"
    with open(dll, "rb") as f:
        data = f.read()
    if bytes([len(ver)]) + ver.encode() not in data:
        return f"{dll} is not version {ver}: build it again"
    if b"Autotest" in data:
        return f"{dll} has the self-test in it: build it with --release"
    if not os.path.isfile(os.path.join(build, BUNDLE)):
        return f"no {BUNDLE} in {build}: build the shader bundle first"
    return None


def manifest(ver):
    return json.dumps({"name": NAME, "version_number": ver, "description": DESCRIPTION, "dependencies": []},
                      indent=2) + "\n"


def make(out_dir, build=None):
    """the zip's path; raises SystemExit with the reason when it cannot be made"""
    build = build or os.path.join(ROOT, "build")
    ver = version()
    why = check(build, ver)
    if why:
        raise SystemExit(why)
    os.makedirs(out_dir, exist_ok=True)
    path = os.path.join(out_dir, f"{AUTHOR}-{PACKAGE}-{ver}.zip")
    part = path + ".part"
    with zipfile.ZipFile(part, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        def put(name, data):
            info = zipfile.ZipInfo(name, STAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            info.create_system = 0
            z.writestr(info, data)
        put("manifest.json", manifest(ver).encode("utf-8"))
        for name, p in files(build):
            with open(p, "rb") as f:
                put(name, f.read())
    os.replace(part, path)
    return path


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--out", default=os.path.join(ROOT, "dist"))
    ap.add_argument("--build", default=os.path.join(ROOT, "build"), help="the build folder (default: build)")
    a = ap.parse_args(argv)
    try:
        path = make(a.out, a.build)
    except SystemExit as e:
        print(f"not packaged: {e}")
        return 1
    with zipfile.ZipFile(path) as z:
        n, raw = len(z.infolist()), sum(i.file_size for i in z.infolist())
    print(f"{path}: {n} files, {raw / 1e6:.2f} MB unpacked, {os.path.getsize(path) / 1e6:.2f} MB")
    return 0


if __name__ == "__main__":
    sys.exit(main())

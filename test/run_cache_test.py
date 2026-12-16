"""Build and run test/CacheTest.cs: the plugin's own cache-reading code (src/CacheModel.cs, src/CacheFormat.cs) over a
real cache, outside Unity, on RETUBED's bundled .NET.

    python run_cache_test.py --dotnet <RETUBED>\\app\\dotnet\\dotnet.exe --roslyn <RETUBED>\\app\\tools\\roslyn
                             --managed <game>\\RETUBED_Data\\Managed [--cache ..\\cache]
"""
import argparse
import glob
import json
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "tools"))
from build import find_csc, is_managed  # noqa: E402


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dotnet", required=True)
    ap.add_argument("--roslyn", required=True)
    ap.add_argument("--managed", required=True, help="the game's Managed folder (for its Newtonsoft.Json.dll)")
    ap.add_argument("--cache", default=os.path.join(HERE, "..", "cache"))
    a = ap.parse_args()
    shared = sorted(glob.glob(os.path.join(os.path.dirname(a.dotnet), "shared", "Microsoft.NETCore.App", "*")))[-1]
    version = os.path.basename(shared)
    refs = [f for f in glob.glob(os.path.join(shared, "*.dll")) if is_managed(f)]
    nj = os.path.join(a.managed, "Newtonsoft.Json.dll")
    out_dir = os.path.join(HERE, "bin")
    os.makedirs(out_dir, exist_ok=True)
    shutil.copy2(nj, out_dir)
    out = os.path.join(out_dir, "CacheTest.dll")
    srcs = [os.path.join(HERE, "CacheTest.cs"), os.path.join(HERE, "..", "src", "CacheModel.cs"), os.path.join(HERE, "..", "src", "CacheFormat.cs"),
            os.path.join(HERE, "..", "src", "CacheStore.cs")]
    rsp = os.path.join(out_dir, "CacheTest.rsp")
    with open(rsp, "w", encoding="utf-8") as f:
        f.write("\n".join(["-nologo", "-noconfig", "-nostdlib+", "-target:exe", "-langversion:latest", "-nullable:disable",
                           f'-out:"{out}"', f'-r:"{nj}"'] + [f'-r:"{r}"' for r in refs] + [f'"{s}"' for s in srcs]) + "\n")
    env = dict(os.environ, DOTNET_ROOT=os.path.dirname(a.dotnet), DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_ROLL_FORWARD="Major")
    r = subprocess.run([a.dotnet, find_csc(a.roslyn), "-noconfig", "@" + rsp], capture_output=True, encoding="utf-8", errors="replace", env=env)
    if r.returncode:
        print(r.stdout + r.stderr)
        return 1
    with open(os.path.join(out_dir, "CacheTest.runtimeconfig.json"), "w") as f:
        json.dump({"runtimeOptions": {"tfm": "net10.0", "framework": {"name": "Microsoft.NETCore.App", "version": version}}}, f)
    r = subprocess.run([a.dotnet, out, os.path.abspath(a.cache)], env=env)
    return r.returncode


if __name__ == "__main__":
    sys.exit(main())

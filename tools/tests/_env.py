"""Where the tests find what they need, from environment variables (nothing local is written into the repository):

    F45_RETUBED   a RETUBED folder that has been set up once (app\\dotnet, app\\tools\\roslyn, app\\python,
                  recompdata\\game): the C# test and the extractor test use it
    F45_PYTHON    RETUBED's Python (a release's app\\python\\python.exe), when it is not F45_RETUBED's
    F45_RECOMP    RETUBED's source (the folder with release\\modman.py in it): the package test installs the zip with it;
                  without it, ..\\..\\..\\recomp next to this repository is tried
A test whose part is missing is skipped, and says what to set.
"""
import glob
import json
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))


def retubed():
    d = os.environ.get("F45_RETUBED")
    return d if d and os.path.isdir(os.path.join(d, "app")) else None


def recomp():
    for d in (os.environ.get("F45_RECOMP"), os.path.join(ROOT, "..", "..", "recomp")):
        if d and os.path.isfile(os.path.join(d, "release", "modman.py")):
            return os.path.normpath(d)
    return None


def python():
    """RETUBED's Python: F45_PYTHON (a release's app\\python\\python.exe), else the one in F45_RETUBED"""
    p = os.environ.get("F45_PYTHON")
    if not p:
        r = retubed()
        p = os.path.join(r, "app", "python", "python.exe") if r else None
    return p if p and os.path.isfile(p) else None


def compile_cs(main, plugin_sources, out_dir):
    """main (a test's .cs) and some of src\\*.cs, compiled with F45_RETUBED's compiler against its .NET and the game's
    Newtonsoft.Json -> (dotnet.exe, the DLL, environment); raises AssertionError with the compiler's output"""
    sys.path.insert(0, os.path.join(ROOT, "tools"))
    from build import find_csc, is_managed
    r = retubed()
    dotnet = os.path.join(r, "app", "dotnet", "dotnet.exe")
    managed = glob.glob(os.path.join(r, "recompdata", "game", "*_Data", "Managed"))
    assert managed, "no recompdata\\game\\*_Data\\Managed in F45_RETUBED"
    shared = sorted(glob.glob(os.path.join(r, "app", "dotnet", "shared", "Microsoft.NETCore.App", "*")))[-1]
    refs = [f for f in glob.glob(os.path.join(shared, "*.dll")) if is_managed(f)]
    nj = os.path.join(managed[0], "Newtonsoft.Json.dll")
    os.makedirs(out_dir, exist_ok=True)
    shutil.copy2(nj, out_dir)
    name = os.path.splitext(os.path.basename(main))[0]
    out = os.path.join(out_dir, name + ".dll")
    src = [main] + [os.path.join(ROOT, "src", n) for n in plugin_sources]
    rsp = os.path.join(out_dir, name + ".rsp")
    with open(rsp, "w", encoding="utf-8") as f:
        f.write("\n".join(["-nologo", "-noconfig", "-nostdlib+", "-target:exe", "-langversion:latest", "-nullable:disable",
                           "-nowarn:CS8632", f'-out:"{out}"', f'-r:"{nj}"'] + [f'-r:"{x}"' for x in refs] +
                          [f'"{x}"' for x in src]) + "\n")
    env = dict(os.environ, DOTNET_ROOT=os.path.dirname(dotnet), DOTNET_MULTILEVEL_LOOKUP="0",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_ROLL_FORWARD="Major", DOTNET_NOLOGO="1")
    c = subprocess.run([dotnet, find_csc(os.path.join(r, "app", "tools", "roslyn")), "-noconfig", "@" + rsp],
                       capture_output=True, encoding="utf-8", errors="replace", env=env)
    assert c.returncode == 0, c.stdout + c.stderr
    with open(os.path.join(out_dir, name + ".runtimeconfig.json"), "w") as f:
        json.dump({"runtimeOptions": {"tfm": "net10.0", "framework": {"name": "Microsoft.NETCore.App",
                                                                      "version": os.path.basename(shared)}}}, f)
    return dotnet, out, env

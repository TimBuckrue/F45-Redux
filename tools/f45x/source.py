"""Find the player's H3VR install (Steam), identify the two Friendly 45 scenes in it, check the build, and open the
files with UnityPy. Read-only: nothing here writes to the install."""
import hashlib
import os
import re

H3VR_APPID = "450540"
SCENE_DAY = "Assets/Scenes/Friendly45/Friendly45_New.unity"
SCENE_NIGHT = "Assets/Scenes/Friendly45/Friendly45_Dark.unity"

# The build this extractor was written and verified against (Steam build 25002541, Unity 5.6.7f1). Another build is
# not refused: the extractor finds the scenes by their names and reports what differs, so a mismatch is a warning.
KNOWN_BUILDS = {
    "25002541": {
        "unity": "5.6.7f1",
        "files": {
            "level11": (191491296, "308120b267cedac3392f091778572d3c426ff25e"),
            "level39": (191520480, "be749b169cb5c8348971228b2f117d9b25e1fb34"),
            "sharedassets11.assets": (15349104, "a8874ada8bfe864dda3947c325691a70e41a6098"),
            "sharedassets39.assets": (643296, "ff6dc8e6163cf18078c0ff3756afb02068214c07"),
            "sharedassets0.assets": (8968156, "f243e6fad4911ed356c675a745cffb225c9e1141"),
            "sharedassets9.assets": (1812816, "b8da3e35a794bf991fa7517628e9cf2bab59c420"),
            "globalgamemanagers": (3613136, "d5e1e165535247b69de30a1a0fe4c4911b74ad7c"),
        },
    },
}


def _steam_roots():
    roots = []
    try:
        import winreg
        for hive, key, val in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
                               (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                               (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath")):
            try:
                with winreg.OpenKey(hive, key) as k:
                    v, _ = winreg.QueryValueEx(k, val)
                    if v:
                        roots.append(os.path.normpath(v))
            except OSError:
                pass
    except ImportError:
        pass
    for d in (r"C:\Program Files (x86)\Steam", r"C:\Program Files\Steam"):
        roots.append(d)
    out = []
    for r in roots:
        if r.lower() not in [x.lower() for x in out] and os.path.isdir(r):
            out.append(r)
    return out


def _libraries(root):
    libs = [root]
    for vdf in (os.path.join(root, "steamapps", "libraryfolders.vdf"), os.path.join(root, "config", "libraryfolders.vdf")):
        try:
            with open(vdf, encoding="utf-8", errors="replace") as f:
                text = f.read()
        except OSError:
            continue
        for m in re.finditer(r'"path"\s+"([^"]+)"', text):
            p = os.path.normpath(m.group(1).replace("\\\\", "\\"))
            if p.lower() not in [x.lower() for x in libs]:
                libs.append(p)
    return libs


def find_install(override=None):
    """(install folder, how it was found) or (None, reason)"""
    if override:
        d = os.path.abspath(override)
        if os.path.basename(d).lower() == "h3vr_data":
            d = os.path.dirname(d)
        if os.path.isfile(os.path.join(d, "h3vr_Data", "globalgamemanagers")):
            return d, "--h3vr"
        return None, f"{override}: no h3vr_Data\\globalgamemanagers in it"
    tried = []
    for root in _steam_roots():
        for lib in _libraries(root):
            d = os.path.join(lib, "steamapps", "common", "H3VR")
            tried.append(d)
            if os.path.isfile(os.path.join(d, "h3vr_Data", "globalgamemanagers")):
                return d, "Steam library " + lib
    return None, "not found in any Steam library (tried: " + "; ".join(tried) + "); give the folder with --h3vr"


def steam_build(install):
    """Steam build id from the app manifest next to the install, if there is one"""
    steamapps = os.path.dirname(os.path.dirname(install))
    acf = os.path.join(steamapps, "appmanifest_%s.acf" % H3VR_APPID)
    try:
        with open(acf, encoding="utf-8", errors="replace") as f:
            m = re.search(r'"buildid"\s+"(\d+)"', f.read())
            return m.group(1) if m else None
    except OSError:
        return None


def sha1_file(path):
    h = hashlib.sha1()
    with open(path, "rb") as f:
        while True:
            b = f.read(1 << 24)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def scene_levels(data_dir):
    """the BuildSettings scene list: path -> 'levelN', plus the Unity version"""
    import UnityPy
    env = UnityPy.load(os.path.join(data_dir, "globalgamemanagers"))
    for o in env.objects:
        if o.type.name == "BuildSettings":
            t = o.read_typetree()
            return {s: "level%d" % i for i, s in enumerate(t["scenes"])}, t.get("m_Version")
    raise RuntimeError("no BuildSettings in globalgamemanagers")


def identify(install, log):
    """check the install; returns a dict describing it (raises on a missing scene)"""
    data = os.path.join(install, "h3vr_Data")
    levels, unity = scene_levels(data)
    if SCENE_DAY not in levels or SCENE_NIGHT not in levels:
        raise RuntimeError("this H3VR build has no %s / %s in its scene list" % (SCENE_DAY, SCENE_NIGHT))
    day, night = levels[SCENE_DAY], levels[SCENE_NIGHT]
    build = steam_build(install)
    info = {"unity": unity, "steam_build": build, "day_level": day, "night_level": night, "files": {}}
    names = [day, night, "sharedassets%s.assets" % day[5:], "sharedassets%s.assets" % night[5:], "sharedassets0.assets",
             "sharedassets9.assets", "globalgamemanagers"]
    for n in names:
        p = os.path.join(data, n)
        info["files"][n] = (os.path.getsize(p), sha1_file(p))
    known = KNOWN_BUILDS.get(build or "")
    match = None
    for bid, kb in KNOWN_BUILDS.items():
        if all(info["files"].get(k) == tuple(v) for k, v in kb["files"].items()):
            match = bid
    info["recognized"] = match
    if match:
        log(f"H3VR build recognized: Steam build {match}, Unity {unity}, {day} + {night}")
    else:
        diff = []
        ref = (known or next(iter(KNOWN_BUILDS.values())))["files"]
        for k, v in ref.items():
            got = info["files"].get(k)
            if got != tuple(v):
                diff.append(f"{k}: {got[0] if got else 'missing'} bytes (expected {v[0]})")
        log("WARNING: this H3VR install is not the build the extractor was verified against "
            f"(Steam build {build or 'unknown'}, Unity {unity}; known: {', '.join(KNOWN_BUILDS)}). "
            "Extraction continues by object names; check the report and the previews. Differences: " + "; ".join(diff))
    return info


def open_env(install, info, extra=()):
    """UnityPy environment over the files the two scenes use; returns (env, {file name: SerializedFile})"""
    import UnityPy
    data = os.path.join(install, "h3vr_Data")
    day, night = info["day_level"], info["night_level"]
    want = [day, night, "sharedassets0.assets"] + list(extra)
    # the scenes' external files, and theirs (one more step: the shared assets refer to sharedassets0/resources)
    for _ in range(3):
        env = UnityPy.load(*[os.path.join(data, n) for n in dict.fromkeys(want) if os.path.isfile(os.path.join(data, n))])
        files = {k.replace("\\", "/").split("/")[-1]: v for k, v in env.files.items()}
        more = []
        for f in files.values():
            for e in getattr(f, "externals", []):
                n = e.path.replace("\\", "/").split("/")[-1]
                if n not in want and os.path.isfile(os.path.join(data, n)):
                    more.append(n)
        if not more:
            break
        want += more
    return env, files

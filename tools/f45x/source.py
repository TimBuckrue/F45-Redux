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


# Steam's own install folder, where Steam's installer puts it; the last guess when the registry names none
DEFAULT_STEAM = r"C:\Program Files (x86)\Steam"
# the files the extractor reads before it looks at the scene list (identify() then checks the two scenes' files)
NEEDED = ("globalgamemanagers", "sharedassets0.assets")
REGISTRY = ((r"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (r"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (r"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"))


def default_cache(tools):
    """where the plugin looks for the cache: <BepInEx>\\cache\\Friendly45Range when tools is the extractor's folder in
    an installed copy (<BepInEx>\\plugins\\<mod>\\tools); else the repository's own "cache" folder"""
    mod = os.path.dirname(os.path.abspath(tools))
    plugins = os.path.dirname(mod)
    if os.path.basename(plugins).lower() == "plugins" and os.path.isdir(os.path.join(os.path.dirname(plugins), "core")):
        return os.path.join(os.path.dirname(plugins), "cache", "Friendly45Range")
    return os.path.join(mod, "cache")


def read_registry(key, value):
    """a string value from the Windows registry, or None"""
    try:
        import winreg
    except ImportError:
        return None
    hive, _, sub = key.partition("\\")
    try:
        with winreg.OpenKey(getattr(winreg, hive), sub) as k:
            v, _ = winreg.QueryValueEx(k, value)
            return v if isinstance(v, str) and v.strip() else None
    except OSError:
        return None


def parse_vdf(text):
    """Valve's KeyValues text (libraryfolders.vdf, appmanifest_*.acf) as nested dicts; keys lower case. A damaged
    file gives what could be read."""
    tokens = re.findall(r'"((?:[^"\\]|\\.)*)"|([{}])', text)
    root, stack, key = {}, [], None
    cur = root
    for s, brace in tokens:
        if brace == "{":
            child = {}
            if key is not None:
                cur[key.lower()] = child
            stack.append(cur)
            cur, key = child, None
        elif brace == "}":
            if not stack:
                break
            cur, key = stack.pop(), None
        elif key is None:
            key = s
        else:
            cur[key.lower()] = s.replace("\\\\", "\\").replace('\\"', '"')
            key = None
    return root


def _read_text(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read()
    except OSError:
        return None


def joined(items):
    """a, b, and c"""
    items = list(items)
    return items[0] if len(items) == 1 else " and ".join(items) if len(items) == 2 else ", ".join(items[:-1]) + ", and " + items[-1]


def _same(a, b):
    return os.path.normcase(os.path.normpath(a)) == os.path.normcase(os.path.normpath(b))


def missing_files(folder):
    """what this folder lacks to be an H3VR install the extractor can read: [] when nothing"""
    data = os.path.join(folder, "h3vr_Data")
    if not os.path.isdir(data):
        return ["h3vr_Data"]
    return [n for n in NEEDED if not os.path.isfile(os.path.join(data, n))]


def steam_roots(registry=read_registry, log=print):
    """Steam's own folders named in the registry (HKCU SteamPath, then HKLM InstallPath)"""
    out = []
    for key, value in REGISTRY:
        v = registry(key, value)
        if not v:
            continue
        p = os.path.normpath(v)
        if any(_same(p, x) for x in out):
            continue
        if os.path.isdir(p):
            log(f"The registry says Steam is in {p}.")
            out.append(p)
        else:
            log(f"The registry names Steam's folder {p}, but it does not exist.")
    if not out:
        log("The registry does not say where Steam is.")
    return out


def steam_libraries(root, log=print):
    """[(library folder, app ids it lists)] from <Steam>\\steamapps\\libraryfolders.vdf, Steam's own folder first.
    Reads both the current format ("path" entries with "apps") and the old one (numbered paths)."""
    libs = [(os.path.normpath(root), set())]
    found = False
    for vdf in (os.path.join(root, "steamapps", "libraryfolders.vdf"), os.path.join(root, "config", "libraryfolders.vdf")):
        text = _read_text(vdf)
        if text is None:
            continue
        found = True
        top = parse_vdf(text)
        body = top.get("libraryfolders") or next(iter(top.values()), {})
        if not isinstance(body, dict):
            continue
        for k, v in body.items():
            if isinstance(v, dict):
                path, apps = v.get("path"), set(v.get("apps", {}).keys()) if isinstance(v.get("apps"), dict) else set()
            elif k.isdigit() and isinstance(v, str):
                path, apps = v, set()
            else:
                continue
            if not path:
                continue
            path = os.path.normpath(path)
            for i, (p, a) in enumerate(libs):
                if _same(p, path):
                    libs[i] = (p, a | apps)
                    break
            else:
                libs.append((path, apps))
    if not found:
        log(f"Steam's library list is not in {root}. Only Steam's own folder is searched.")
    return libs


def in_library(lib, log=print):
    """H3VR's folder in one Steam library, from its app manifest (appmanifest_450540.acf, "installdir"), or None"""
    steamapps = os.path.join(lib, "steamapps")
    acf = os.path.join(steamapps, "appmanifest_%s.acf" % H3VR_APPID)
    text = _read_text(acf)
    if text is None:
        return None
    st = parse_vdf(text).get("appstate", {})
    installdir = st.get("installdir") if isinstance(st, dict) else None
    if not installdir:
        log(f"Steam's app manifest {acf} names no install folder.")
        return None
    d = os.path.join(steamapps, "common", installdir)
    log(f"Steam's app manifest in {lib} says H3VR is in {d}.")
    return d


def find_install(override=None, registry=read_registry, log=print, steam=True, default_steam=DEFAULT_STEAM):
    """(install folder, how it was found) or (None, why not). Looks, in this order, in: the folder given (the
    plugin's General.H3VRPath, or --h3vr); every Steam library, through Steam's folder in the registry, its
    libraryfolders.vdf, and H3VR's app manifest; Steam's standard folder on C:. Each step is logged."""
    if override:
        d = os.path.abspath(override.strip().strip('"'))
        if os.path.basename(d).lower() in ("h3vr_data", "h3vr.exe"):
            d = os.path.dirname(d)
        miss = missing_files(d)
        if not miss:
            log(f"H3VR is in {d}, the folder in the settings.")
            return d, "the folder in the settings"
        log(f"The folder in the settings, {d}, is not an H3VR install. Looking in Steam instead.")
    if not steam:
        return None, "Steam was not searched."
    tried, seen = [], []
    roots = steam_roots(registry, log)
    if not any(_same(r, default_steam) for r in roots):
        if os.path.isdir(default_steam):
            log(f"Trying Steam's standard folder, {default_steam}.")
            roots.append(default_steam)
    for root in roots:
        libs = steam_libraries(root, log)
        new = [(p, a) for p, a in libs if not any(_same(p, s) for s in seen)]
        seen += [p for p, _ in new]
        if new:
            log(("Steam's library is " if len(new) == 1 else "Steam's libraries are ") + joined(p for p, _ in new) + ".")
        # a library whose list names H3VR's app id first: that is where Steam says it is
        new.sort(key=lambda x: H3VR_APPID not in x[1])
        for lib, apps in new:
            if not os.path.isdir(lib):
                log(f"The Steam library {lib} is not there. Its drive may be unplugged.")
                continue
            cands = []
            d = in_library(lib, log)
            if d:
                cands.append(d)
            plain = os.path.join(lib, "steamapps", "common", "H3VR")
            if not any(_same(plain, c) for c in cands):
                cands.append(plain)
            for c in cands:
                tried.append(c)
                miss = missing_files(c)
                if not miss:
                    log(f"H3VR is in {c}.")
                    return c, "Steam library " + lib
                if os.path.isdir(c):
                    log(f"{c} is there, but it is not a complete H3VR install. It lacks {joined(miss)}.")
    if not tried:
        return None, "Steam was not found."
    return None, "It is not in any of Steam's libraries. Places looked in: " + ", ".join(tried) + "."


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


def identify(install, log, say=None, warn=None):
    """check the install; returns a dict describing it (raises on a missing scene). say and warn: the lines for the
    player (the plugin relays them), besides the log's own."""
    data = os.path.join(install, "h3vr_Data")
    levels, unity = scene_levels(data)
    if SCENE_DAY not in levels or SCENE_NIGHT not in levels:
        raise RuntimeError("this H3VR build has no Friendly 45 Range in its scene list (%s, %s)" % (SCENE_DAY, SCENE_NIGHT))
    for n in (levels[SCENE_DAY], levels[SCENE_NIGHT]):
        if not os.path.isfile(os.path.join(data, n)):
            raise RuntimeError("the H3VR install is incomplete (h3vr_Data\\%s is missing): let Steam verify H3VR's files" % n)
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
        if say:
            say(f"H3VR is Steam build {match}, the build this mod was made for.")
    else:
        if warn:
            warn(f"H3VR is Steam build {build or 'unknown'}. This mod was made for build {joined(KNOWN_BUILDS)}. "
                 "The levels are converted anyway. Report anything that looks wrong in them.")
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

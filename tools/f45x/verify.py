"""Check a written cache on its own (no H3VR install needed): every file parses, sizes and hashes match the manifest,
every reference is in range, every mesh's indices are inside its vertices. Returns a list of problems."""
import hashlib
import json
import math
import os

from . import meshes as MS
from . import textures as T

SUPPORTED = {T.DXT1, T.DXT5, T.BC6H, T.BC7, T.RGB24, T.RGBA32}


def is_runtime_file(rel):
    """4.3: a file the plugin writes into the cache folder while the game runs, not converted data: the Vendo's icons
    (vendo_*.png at the top) and anything in runtime/. Not in the manifest, never checked (src/CacheStore.cs,
    IsRunTimeFile, says the same)."""
    r = rel.replace("\\", "/")
    low = r.lower()
    return low.startswith("runtime/") or ("/" not in r and low.startswith("vendo_") and low.endswith(".png"))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while True:
            b = f.read(1 << 22)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def verify(cache, deep=True, log=print):
    problems = []

    def bad(msg):
        problems.append(msg)
        log("  FAIL " + msg)

    mpath = os.path.join(cache, "manifest.json")
    if not os.path.isfile(mpath):
        bad("manifest.json missing")
        return problems
    man = json.load(open(mpath, encoding="utf-8"))
    for name, meta in man.get("files", {}).items():
        if is_runtime_file(name):
            continue
        p = os.path.join(cache, name)
        if not os.path.isfile(p):
            bad(f"{name}: missing")
            continue
        if os.path.getsize(p) != meta["size"]:
            bad(f"{name}: {os.path.getsize(p)} bytes, manifest says {meta['size']}")
        elif deep and sha256(p) != meta["sha256"]:
            bad(f"{name}: hash differs from the manifest")
    scene = json.load(open(os.path.join(cache, "scene.json"), encoding="utf-8"))
    ntex, nmat, nmesh, nrend = len(scene["textures"]), len(scene["materials"]), len(scene["meshes"]), len(scene["renderers"])
    # textures
    for t in scene["textures"]:
        buf = open(os.path.join(cache, t["file"]), "rb").read()
        try:
            h = T.read_f45t(buf)
        except Exception as ex:
            bad(f"{t['file']}: {ex}")
            continue
        if h["format"] not in SUPPORTED:
            bad(f"{t['file']}: format {h['format']} not loadable by the plugin")
        need = T.chain_size(h["format"], h["width"], h["height"], h["mips"])
        if len(h["data"]) != need:
            bad(f"{t['file']}: {len(h['data'])} data bytes, expected {need} for {h['width']}x{h['height']} {h['mips']} mips")
        if h["mips"] > T.full_mips(h["width"], h["height"]):
            bad(f"{t['file']}: {h['mips']} mips is more than a full chain")
    # cubemaps
    for vname, envd in scene["environment"].items():
        for key in ("skybox", "reflection"):
            d = envd.get(key) or {}
            f = d.get("file")
            if not f:
                continue
            buf = open(os.path.join(cache, f), "rb").read()
            try:
                c = T.read_f45c(buf)
            except Exception as ex:
                bad(f"{f}: {ex}")
                continue
            need = T.chain_size(c["format"], c["size"], c["size"], c["mips"])
            if c["face_bytes"] != need:
                bad(f"{f}: {c['face_bytes']} bytes per face, expected {need}")
    # materials
    for m in scene["materials"]:
        for k in ("base", "normal", "pbr"):
            if m[k] >= ntex:
                bad(f"material {m['id']} {m['name']}: {k} texture {m[k]} out of range")
        if m["template"] not in ("PBR", "PBR_N", "PBR_EMIT", "PBR_N_EMIT", "CUT_PBR_N", "CUT_ROUGH"):
            bad(f"material {m['id']}: unknown template {m['template']}")
    # meshes
    mb = os.path.join(cache, "meshes.bin")
    size = os.path.getsize(mb)
    with open(mb, "rb") as f:
        for m in scene["meshes"]:
            if m["off"] + m["len"] > size:
                bad(f"mesh {m['id']}: past the end of meshes.bin")
                continue
            if not deep:
                continue
            f.seek(m["off"])
            blob = f.read(m["len"])
            if hashlib.sha1(blob).hexdigest() != m["sha1"]:
                bad(f"mesh {m['id']}: content hash differs")
            u = MS.unpack(blob, m["v"], m["flags"], m["i"])
            if u["idx"] and max(u["idx"]) >= m["v"]:
                bad(f"mesh {m['id']} {m['name']}: index {max(u['idx'])} >= {m['v']} vertices")
            if len(u["idx"]) % 3:
                bad(f"mesh {m['id']}: index count not a multiple of 3")
            if any(not math.isfinite(c) for p in u["pos"] for c in p):
                bad(f"mesh {m['id']}: non-finite position")
            b = MS.bounds(u["pos"])
            if any(abs(b[k] - m["bounds"][k]) > 1e-3 for k in range(6)):
                bad(f"mesh {m['id']}: bounds differ from the index")
    # renderers, lods, colliders, bodies
    paths = {b["path"] for b in scene["bodies"]}
    for r in scene["renderers"]:
        if r["mesh"] >= nmesh or (r["mesh"] < 0 and not r.get("primitive")):
            bad(f"renderer {r['id']}: mesh {r['mesh']} out of range")
        for mi in r["mats"]:
            if mi >= nmat:
                bad(f"renderer {r['id']}: material {mi} out of range")
        if r["mesh"] >= 0 and len(r["mats"]) > len(scene["meshes"][r["mesh"]]["sub"]):
            bad(f"renderer {r['id']}: more materials than submeshes")
        if r.get("body_path") and r["body_path"] not in paths:
            bad(f"renderer {r['id']}: body {r['body_path']} unknown")
        if not r["mask"]:
            bad(f"renderer {r['id']}: in no variant")
    for g in scene["lodgroups"]:
        for L in g["lods"]:
            for rid in L["renderers"]:
                if rid >= nrend:
                    bad(f"lod group {g['id']}: renderer {rid} out of range")
    for c in scene["colliders"]:
        if c["type"] == "mesh" and c["mesh"] >= nmesh:
            bad(f"collider {c['id']}: mesh out of range")
        if c.get("body_path") and c["body_path"] not in paths:
            bad(f"collider {c['id']}: body {c['body_path']} unknown")
    for b in scene["bodies"]:
        for j in b["joints"]:
            if j.get("connected") and j["connected"] not in paths:
                bad(f"body {b['path']}: joint connected to {j['connected']}, not a body")
    # the clay thrower (format 7): panel sprites' textures, fonts, references between its panel objects, sounds
    fl = (scene.get("breakables") or {}).get("flinger")
    if fl:
        nn = len(fl["nodes"])
        nsfx = len(scene["breakables"].get("sfx") or [])
        for s in fl["sprites"]:
            if not 0 <= s["texture"] < ntex:
                bad(f"thrower sprite {s['name']}: texture {s['texture']} out of range")
        for f in fl["fonts"]:
            if not os.path.isfile(os.path.join(cache, f["file"])):
                bad(f"thrower font {f['file']} missing")
        for i, n in enumerate(fl["nodes"]):
            if n["parent"] >= i:
                bad(f"thrower panel object {i} {n['name']}: parent {n['parent']} not before it")
            if "image" in n and n["image"]["sprite"] >= len(fl["sprites"]):
                bad(f"thrower panel object {n['name']}: sprite out of range")
            if "text" in n and n["text"]["font"] >= len(fl["fonts"]):
                bad(f"thrower panel object {n['name']}: font out of range")
            for c in (n.get("button") or {}).get("calls", []):
                if c["target"] != "flinger" and not (isinstance(c["target"], int) and 0 <= c["target"] < nn and "set" in fl["nodes"][c["target"]]):
                    bad(f"thrower button {n['name']}: call {c['method']} has no target")
            for b in (n.get("set") or {}).get("buttons", []):
                if not 0 <= b < nn:
                    bad(f"thrower button set {n['name']}: button out of range")
        for k, v in fl["fields"].items():
            if not 0 <= v < nn:
                bad(f"thrower field {k} unresolved")
        for a in [fl["fire"]] + fl["beeps"]:
            if not a["clips"] or any(not 0 <= c < nsfx for c in a["clips"]):
                bad("thrower sound without clips")
        if len(fl["beeps"]) < 2:
            bad("thrower: fewer than two beeps")
    # 2.11 (cache format 8): the flashlights under lights/
    from . import lights as LT
    nlights = LT.verify(cache, bad)
    if scene.get("lights") and nlights != scene["lights"].get("count"):
        bad(f"lights/lights.json holds {nlights} flashlights, scene.json says {scene['lights'].get('count')}")
    for v in ("day", "night"):
        lv = scene["levels"].get(v)
        if not lv:
            bad(f"no name/thumbnail for {v}")
        elif lv.get("thumbnail") and not os.path.isfile(os.path.join(cache, lv["thumbnail"])):
            bad(f"{v}: thumbnail file missing")
    log(f"  verify: {ntex} textures, {nmat} materials, {nmesh} meshes, {nrend} renderers, {len(scene['colliders'])} colliders, "
        f"{len(scene['bodies'])} bodies: {len(problems)} problem(s)")
    return problems

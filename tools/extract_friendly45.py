"""Friendly 45 Range for RETUBED: extract the level from the player's own H3VR install into a local cache.

    <RETUBED>\\app\\python\\python.exe extract_friendly45.py [--h3vr <H3VR folder>] [--out <cache folder>]

Finds H3VR through Steam (or --h3vr), checks the build, reads the two Friendly 45 scenes (day: Friendly45_New,
night: Friendly45_Dark), and writes the cache the plugin loads: meshes, textures, materials, colliders, lights,
skies, the two main-menu thumbnails, and a manifest. Nothing is written into the H3VR install, and nothing in the
cache may be shared: it is H3VR's content, converted on this PC.

Options:
  --h3vr DIR        the H3VR folder (the one with h3vr_Data in it), if Steam lookup does not find it
  --out DIR         where the cache goes (default: the "cache" folder next to this script's folder, which is where
                    the plugin looks: BepInEx\\plugins\\Friendly45Range\\cache)
  --no-previews     skip the preview images (faster)
  --verify-only     check an existing cache and stop
  --terrain-res N   resolution of the baked ground textures (default 4096 near the range, 2048 further out)
  --sky-max N       largest face size kept for cubemap skies (default 4096, i.e. all of it)
"""
import argparse
import hashlib
import json
import os
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

from f45x import FORMAT_VERSION, EXTRACTOR_VERSION  # noqa: E402
from f45x import source as SRC  # noqa: E402
from f45x import verify as VF  # noqa: E402

OWN_FILES = ("scene.json", "meshes.bin", "manifest.json", "report.json", "thumb_day.png", "thumb_night.png",
             "sky_day.f45c", "sky_night.f45c", "refl_day.f45c", "refl_night.f45c", "ambience.wav", "extract_log.txt")


def main(argv=None):
    ap = argparse.ArgumentParser(description="Extract Friendly 45 Range from H3VR into the plugin's cache")
    ap.add_argument("--h3vr")
    ap.add_argument("--out", default=os.path.normpath(os.path.join(HERE, "..", "cache")))
    ap.add_argument("--no-previews", action="store_true")
    ap.add_argument("--verify-only", action="store_true")
    ap.add_argument("--terrain-res", type=int, default=0)
    ap.add_argument("--sky-max", type=int, default=4096)
    a = ap.parse_args(argv)
    out = os.path.abspath(a.out)
    os.makedirs(out, exist_ok=True)
    logf = open(os.path.join(out, "extract_log.txt"), "a" if a.verify_only else "w", encoding="utf-8")

    def log(msg):
        line = time.strftime("%H:%M:%S ") + msg
        print(line, flush=True)
        logf.write(line + "\n")
        logf.flush()

    import faulthandler
    faulthandler.enable(file=logf)
    log(f"Friendly 45 Range extractor {EXTRACTOR_VERSION} (cache format {FORMAT_VERSION}); Python {sys.version.split()[0]}")
    if a.verify_only:
        problems = VF.verify(out, deep=True, log=log)
        log("verify: " + ("OK" if not problems else f"{len(problems)} problem(s)"))
        return 0 if not problems else 1
    install, how = SRC.find_install(a.h3vr)
    if not install:
        log("H3VR not found: " + how)
        return 2
    if os.path.commonpath([os.path.abspath(install), out]) == os.path.abspath(install):
        log("refusing to write the cache inside the H3VR install; choose another --out")
        return 2
    log(f"H3VR: {install} ({how})")
    # a cache is complete only once manifest.json is written (last); remove the old one and the old files we own
    for n in OWN_FILES:
        p = os.path.join(out, n)
        if n != "extract_log.txt" and os.path.isfile(p):
            os.remove(p)
    for d in ("tex", "previews", "ui"):
        dd = os.path.join(out, d)
        if os.path.isdir(dd):
            for f in os.listdir(dd):
                if f.endswith((".f45t", ".png", ".jpg", ".ttf")):
                    os.remove(os.path.join(dd, f))
    from f45x.extract import Extractor
    ex = Extractor(install, out, {"previews": not a.no_previews, "terrain_res": a.terrain_res, "sky_max": a.sky_max,
                                    "trace_file": logf}, log)
    try:
        scene = ex.run()
    except Exception:
        log("extraction failed:\n" + traceback.format_exc())
        return 3
    st = scene["stats"]
    for v in ("day", "night"):
        s = st[v]
        log(f"{v}: {s['renderers']} renderers, {s['triangles_lod0']:,} triangles at LOD0 ({s['triangles_all_lods']:,} all LODs), "
            f"{s['lodgroups']} LOD groups, {s['colliders']} colliders {s['collider_types']} "
            f"({s['colliders_surface_guessed']} surfaces guessed from names, no PMat), {s['bodies']} physics bodies")
    log(f"shared: {st['meshes']} meshes ({st['mesh_vertices']:,} vertices), {st['materials']} materials "
        f"({st['materials_fallback']} fallback) {st['materials_by_template']}, {st['textures']} textures ({st['texture_bytes'] / 1e6:.1f} MB)")
    # manifest last: names, sizes, hashes
    files = {}
    for root, _, names in os.walk(out):
        for n in names:
            p = os.path.join(root, n)
            rel = os.path.relpath(p, out).replace("\\", "/")
            if rel.startswith(("previews/", "analysis_tmp/")) or rel in ("manifest.json", "extract_log.txt", "report.json"):
                continue
            files[rel] = {"size": os.path.getsize(p), "sha256": VF.sha256(p)}
    total = sum(f["size"] for f in files.values())
    manifest = {"format": FORMAT_VERSION, "extractor": EXTRACTOR_VERSION, "complete": True,
                "created": time.strftime("%Y-%m-%d %H:%M:%S"), "source": ex.report["source"],
                "levels": {k: {kk: vv for kk, vv in v.items()} for k, v in scene["levels"].items()},
                "stats": st, "total_bytes": total, "files": files,
                "note": "H3VR content converted on this PC from the player's own install. Do not redistribute."}
    with open(os.path.join(out, "report.json"), "w", encoding="utf-8") as f:
        json.dump(ex.report, f, indent=1)
    if not a.no_previews:
        log("previews")
        from f45x import previews as PV
        pv = os.path.join(out, "previews")
        os.makedirs(pv, exist_ok=True)
        try:
            spawn = scene["points"].get("spawn", {}).get("pos", [0, 0, 0])
            n1 = PV.top_down(out, scene, 1, (spawn[0], spawn[2] + 30), 120, 2048, os.path.join(pv, "top_range_day.png"))
            n2 = PV.top_down(out, scene, 1, (0, 0), 2600, 2048, os.path.join(pv, "top_wide_day.png"))
            PV.colliders_map(out, scene, 1, (spawn[0], spawn[2] + 30), 120, 2048, os.path.join(pv, "colliders_range_day.png"))
            PV.colliders_map(out, scene, 2, (spawn[0], spawn[2] + 30), 120, 2048, os.path.join(pv, "colliders_range_night.png"))
            PV.contact_sheet(out, scene, os.path.join(pv, "textures.jpg"))
            PV.thrower_panel(out, scene, os.path.join(pv, "thrower_panel.png"))
            log(f"  previews in {pv} ({n1:,} and {n2:,} triangles drawn)")
        except Exception:
            log("previews failed (the cache itself is fine):\n" + traceback.format_exc())
    with open(os.path.join(out, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=1)
    log(f"cache written: {out} ({len(files)} files, {total / 1e6:.1f} MB)")
    log("verifying")
    problems = VF.verify(out, deep=True, log=log)
    if problems:
        log(f"verify found {len(problems)} problem(s); see above")
        return 4
    log(f"done in {time.time() - t_start:.0f} s: the cache is complete")
    return 0


t_start = time.time()
if __name__ == "__main__":
    sys.exit(main())

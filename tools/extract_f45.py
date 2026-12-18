"""F45-Redux for RETUBED: extract the level from the player's own H3VR install into a local cache.

    <RETUBED>\\app\\python\\python.exe extract_f45.py [--h3vr <H3VR folder>] [--out <cache folder>]

Finds H3VR (--h3vr, then Steam), checks the build, reads the two Friendly 45 scenes (day: Friendly45_New, night:
Friendly45_Dark), and writes the cache the plugin loads: meshes, textures, materials, colliders, lights, skies, the
two main-menu thumbnails, and a manifest. Since 2.11 it also converts H3VR's six flashlight attachments (lights/). Nothing is written into the H3VR install, and nothing in the cache may be
shared: it is H3VR's content, converted on this PC.

Since 4.0 the plugin runs this itself on the game's first start (with --progress, --no-previews, --no-lock, and
--parent-pid, into a temporary folder it renames when this finishes). Run by hand, it writes --out directly.

Options:
  --h3vr DIR        the H3VR folder (the one with h3vr_Data in it); Steam is searched when it is not H3VR
  --out DIR         where the cache goes. Default: where the plugin looks (BepInEx\\cache\\F45Redux) when this
                    script is in an installed copy of the mod, else the "cache" folder of the repository
  --no-previews     skip the preview images (faster)
  --verify-only     check an existing cache and stop
  --terrain-res N   resolution of the baked ground textures (default 4096 near the range, 2048 further out)
  --sky-max N       largest face size kept for cubemap skies (default 4096, i.e. all of it)
  --progress        also print "@@F45 ..." lines for the plugin (steps, stages, the reason of a failure)
  --parent-pid N    stop when process N (the game) ends
  --no-lock         do not take <out>.lock (the plugin holds it)
  --no-steam        do not search Steam (only --h3vr)

Exit status: 0 done, 2 H3VR not found, 3 extraction failed, 4 the result did not verify, 5 the game ended,
6 a bad --out, 7 another program is writing this cache, 8 not enough free disk space.
"""
import argparse
import hashlib
import json
import os
import re
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

from f45x import FORMAT_VERSION, EXTRACTOR_VERSION  # noqa: E402
from f45x import source as SRC  # noqa: E402
from f45x import verify as VF  # noqa: E402

# the stages the player sees, in order: (start of the extractor's own log line, the stage's name, its usual length in
# seconds on a fast PC, from a full run on RETUBED's Python). The percent shown is the share of the usual total.
STAGES = (
    ("H3VR: ", "checking H3VR's files", 2),
    ("loading the scenes", "reading H3VR's scenes", 1),
    ("day: ", "the day level", 28),
    ("night: ", "the night level", 18),
    ("vault props", "props and targets", 9),
    ("flashlights", "flashlights", 4),
    ("environment", "sky and lighting", 1),
    ("thumbnails and texts", "menu pictures and sounds", 11),
    ("textures", "textures", 7),
    ("previews", "preview pictures", 23),
    ("verifying", "checking the result", 7),
)
NEED_FREE = 1 << 30            # bytes of free disk space asked for (the cache is about 860 MB)
COUNT_LINE = re.compile(r"^\s+(\S.*?) (\d+)/(\d+)$")      # a stage's count line: "  textures 40/300"


class Progress:
    """the "@@F45" lines the plugin relays to the player's log (only with --progress)"""

    def __init__(self, on, previews):
        self.on = on
        self.stages = [s for s in STAGES if previews or s[1] != "preview pictures"]
        total = float(sum(s[2] for s in self.stages))
        self.marks, acc = [], 0
        for s in self.stages:
            self.marks.append((round(acc * 100 / total), round((acc + s[2]) * 100 / total)))
            acc += s[2]
        self.i = -1

    def emit(self, verb, text=""):
        if self.on:
            print(f"@@F45 {verb} {text}".rstrip(), flush=True)

    def seen(self, msg):
        """a line of the extractor's log: a stage begins when it is the first line of a later stage. 2.11.2: the stage
        is also step n of the run's steps, and a stage's own count line ("  textures 40/300") gives its items done"""
        for j in range(self.i + 1, len(self.stages)):
            if msg.startswith(self.stages[j][0]):
                self.i = j
                a, b = self.marks[j]
                self.emit("stage", f"{a} {b} {self.stages[j][2]} {self.stages[j][1]}")
                self.emit("step", f"{j + 1} {len(self.stages)} {self.stages[j][1]}")
                return
        if self.i >= 0:
            m = COUNT_LINE.match(msg)
            if m and m.group(1) == self.stages[self.i][0].strip():
                self.emit("count", f"{m.group(2)} {m.group(3)}")


def watch_parent(pid, log):
    """ends this process (exit 5) when process pid ends: a conversion started by the game stops with the game"""
    import ctypes
    import threading
    k = ctypes.windll.kernel32
    k.OpenProcess.restype = ctypes.c_void_p
    k.OpenProcess.argtypes = (ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32)
    k.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_uint32)
    h = k.OpenProcess(0x00100000, 0, pid)          # SYNCHRONIZE
    if not h:
        log(f"the game's process {pid} could not be watched")
        return

    def wait():
        k.WaitForSingleObject(h, 0xFFFFFFFF)
        os._exit(5)
    threading.Thread(target=wait, daemon=True).start()


def take_lock(out):
    """<out>.lock, open for as long as this runs; None when the game holds it (it opens it unshared)"""
    os.makedirs(os.path.dirname(out.rstrip("\\/")) or ".", exist_ok=True)
    try:
        return open(out.rstrip("\\/") + ".lock", "a+b")
    except PermissionError:
        return None


OWN_FILES = ("scene.json", "meshes.bin", "manifest.json", "report.json", "thumb_day.png", "thumb_night.png",
             "sky_day.f45c", "sky_night.f45c", "refl_day.f45c", "refl_night.f45c", "ambience.wav", "extract_log.txt")


def main(argv=None):
    ap = argparse.ArgumentParser(description="Extract the Friendly 45 Range levels from H3VR into the F45-Redux plugin's cache")
    ap.add_argument("--h3vr")
    ap.add_argument("--out", default=None)
    ap.add_argument("--no-previews", action="store_true")
    ap.add_argument("--verify-only", action="store_true")
    ap.add_argument("--terrain-res", type=int, default=0)
    ap.add_argument("--sky-max", type=int, default=4096)
    ap.add_argument("--progress", action="store_true")
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--no-lock", action="store_true")
    ap.add_argument("--no-steam", action="store_true")
    a = ap.parse_args(argv)
    pg = Progress(a.progress, not a.no_previews)
    out = os.path.abspath(a.out or SRC.default_cache(HERE))
    lock = None
    if not a.no_lock and not a.verify_only:
        lock = take_lock(out)
        if lock is None:
            print(f"{out} is being written by the game (it holds {out}.lock): close the game first")
            pg.emit("fail", "another program is writing the converted levels")
            return 7
    try:
        os.makedirs(out, exist_ok=True)
        logf = open(os.path.join(out, "extract_log.txt"), "a" if a.verify_only else "w", encoding="utf-8")
    except OSError as e:
        print(f"{out}: {e}")
        pg.emit("fail", f"the folder {out} could not be written ({e.strerror or e})")
        return 6

    def log(msg):
        line = time.strftime("%H:%M:%S ") + msg
        print(line, flush=True)
        logf.write(line + "\n")
        logf.flush()
        pg.seen(msg)

    def say(msg):
        log(msg)
        pg.emit("say", msg)

    def warn(msg):
        log("WARNING: " + msg)
        pg.emit("warn", msg)

    import faulthandler
    faulthandler.enable(file=logf)
    log(f"F45-Redux extractor {EXTRACTOR_VERSION} (cache format {FORMAT_VERSION}); Python {sys.version.split()[0]}")
    if a.parent_pid:
        watch_parent(a.parent_pid, log)
    if a.verify_only:
        problems = VF.verify(out, deep=True, log=log)
        log("verify: " + ("OK" if not problems else f"{len(problems)} problem(s)"))
        return 0 if not problems else 1
    try:
        return run(a, out, logf, log, say, warn, pg)
    except Exception as e:
        log("extraction failed:\n" + traceback.format_exc())
        pg.emit("fail", f"an error stopped it ({e.__class__.__name__}: {e})")
        return 3
    finally:
        if lock:
            lock.close()


def run(a, out, logf, log, say, warn, pg):
    say("Looking for H3VR.")
    install, how = SRC.find_install(a.h3vr, log=say, steam=not a.no_steam)
    if not install:
        log("H3VR not found: " + how)
        pg.emit("fail", "H3VR was not found. " + how)
        return 2
    if os.path.commonpath([os.path.normcase(os.path.abspath(install)), os.path.normcase(out)]) == os.path.normcase(os.path.abspath(install)):
        log("refusing to write the cache inside the H3VR install; choose another --out")
        pg.emit("fail", "the folder for the converted levels is inside the H3VR install")
        return 6
    import shutil
    free = shutil.disk_usage(out).free
    if free < NEED_FREE:
        log(f"only {free / 1e6:.0f} MB free on the drive of {out}; about {NEED_FREE / 1e6:.0f} MB are needed")
        pg.emit("fail", f"there is not enough free disk space ({free / 1e6:.0f} MB free on the drive of {out}, about "
                        f"{NEED_FREE / 1e6:.0f} MB needed)")
        return 8
    log(f"H3VR: {install} ({how})")
    # a cache is complete only once manifest.json is written (last); remove the old one and the old files we own
    for n in OWN_FILES:
        p = os.path.join(out, n)
        if n != "extract_log.txt" and os.path.isfile(p):
            os.remove(p)
    for d in ("tex", "previews", "ui", "lights", "lights/tex", "lights/sfx"):
        dd = os.path.join(out, d)
        if os.path.isdir(dd):
            for f in os.listdir(dd):
                if f.endswith((".f45t", ".png", ".jpg", ".ttf", ".wav", ".json", ".bin")):
                    os.remove(os.path.join(dd, f))
    from f45x.extract import Extractor
    ex = Extractor(install, out, {"previews": not a.no_previews, "terrain_res": a.terrain_res, "sky_max": a.sky_max,
                                    "trace_file": logf, "say": say, "warn": warn}, log)
    try:
        scene = ex.run()
    except Exception as e:
        log("extraction failed:\n" + traceback.format_exc())
        pg.emit("fail", f"reading H3VR failed ({e.__class__.__name__}: {e})")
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
            if rel.startswith(("previews/", "analysis_tmp/")) or rel in ("manifest.json", "extract_log.txt", "report.json") \
                    or VF.is_runtime_file(rel):      # 4.3: the plugin's own icons, left by an earlier game in this folder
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
        pg.emit("fail", f"the converted files did not pass their check ({len(problems)} problem(s))")
        return 4
    log(f"done in {time.time() - t_start:.0f} s: the cache is complete")
    pg.emit("done", f"{time.time() - t_start:.0f}")
    return 0


t_start = time.time()
if __name__ == "__main__":
    sys.exit(main())

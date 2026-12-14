"""Compare two Friendly 45 benchmark runs (the self-test's -f45-bench output; notes/DESIGN.md 3.8).

    python bench_compare.py <before folder> <after folder> [--level day|night] [--pictures-only] [--within <config_a> <config_b>]

Each folder is a self-test output folder (the one with F45_<level>_bench.csv and bench/). Prints, per setting and spot:
the frame time, draw calls, SetPass calls, and triangles before and after, and for every picture both runs have, whether
it is identical, and if not the largest channel difference and the share of pixels that differ. With --within, compares
two settings of the "after" run with each other (for example base and casters_unsorted: the same frame drawn two ways).
Needs Pillow and numpy (RETUBED's bundled Python has Pillow; numpy is optional: without it the pictures are compared
pixel by pixel in Python, slowly)."""
import csv
import os
import sys

try:
    import numpy as np
except ImportError:          # pragma: no cover
    np = None
from PIL import Image


def load(folder, level):
    for sub in ("", "pictures"):
        p = os.path.join(folder, sub, "F45_%s_bench.csv" % level)
        if os.path.exists(p):
            with open(p, newline="") as f:
                return {(r["config"], r["spot"]): r for r in csv.DictReader(f)}, os.path.dirname(p)
    raise SystemExit("no F45_%s_bench.csv in %s" % (level, folder))


def num(r, k):
    try:
        return float(r.get(k) or "nan")
    except ValueError:
        return float("nan")


def live_mask(a, b):
    """pixels that differ between two pictures of the same setting in one run (things that move by themselves: the clay
    thrower's panel); grown by 4 pixels. None without numpy or when a picture is missing"""
    if np is None or not (os.path.exists(a) and os.path.exists(b)):
        return None
    x = np.asarray(Image.open(a).convert("RGB")).astype(np.int16)
    y = np.asarray(Image.open(b).convert("RGB")).astype(np.int16)
    if x.shape != y.shape:
        return None
    m = np.abs(x - y).max(axis=2) > 0
    g = m.copy()
    for dy in range(-4, 5):
        for dx in range(-4, 5):
            g |= np.roll(np.roll(m, dy, 0), dx, 1)
    return g


def dyn_mask(folder, level, spot):
    """3.8.2: the run's mask of objects that move or settle (white), grown by 4 pixels; None when absent"""
    if np is None:
        return None
    p = os.path.join(folder, "bench", "F45_%s_dynmask_%s.png" % (level, spot))
    if not os.path.exists(p):
        return None
    m = np.asarray(Image.open(p).convert("L")) > 127
    g = m.copy()
    for dy in range(-4, 5):
        for dx in range(-4, 5):
            g |= np.roll(np.roll(m, dy, 0), dx, 1)
    return g


def union(*ms):
    out = None
    for m in ms:
        if m is None:
            continue
        out = m.copy() if out is None else (out | m if out.shape == m.shape else out)
    return out


def picture_diff(a, b, live=None):
    ia, ib = Image.open(a).convert("RGB"), Image.open(b).convert("RGB")
    if ia.size != ib.size:
        return "different sizes %s vs %s" % (ia.size, ib.size)
    if np is not None:
        x = np.asarray(ia).astype(np.int16)
        y = np.asarray(ib).astype(np.int16)
        d = np.abs(x - y).max(axis=2)
        if not d.any():
            return "identical"
        if live is not None and live.shape == d.shape:
            out = d[~live]
            if not out.any():
                return "identical outside the parts that move by themselves (%.4f %% of the picture; max %d/255 there)" % (live.mean() * 100, d[live].max())
            return "max %d/255 outside the moving parts, %.4f %% of pixels differ there (%.4f %% by more than 2/255)" % (
                out.max(), (out > 0).mean() * 100, (out > 2).mean() * 100)
        return "max %d/255, %.4f %% of pixels differ (%.4f %% by more than 2/255)" % (d.max(), (d > 0).mean() * 100, (d > 2).mean() * 100)
    pa, pb = ia.tobytes(), ib.tobytes()
    if pa == pb:
        return "identical"
    diff = [abs(u - v) for u, v in zip(pa, pb)]
    return "max %d/255, %d channel values differ" % (max(diff), sum(1 for v in diff if v))


def main():
    args = sys.argv[1:]
    level = "day"
    if "--level" in args:
        i = args.index("--level"); level = args[i + 1]; del args[i:i + 2]
    pictures_only = "--pictures-only" in args
    if pictures_only:
        args.remove("--pictures-only")
    within = None
    if "--within" in args:
        i = args.index("--within"); within = (args[i + 1], args[i + 2]); del args[i:i + 3]
    if within:
        after, adir = load(args[0], level)
        spots = sorted({s for (c, s) in after if c == within[0]})
        for s in spots:
            ra, rb = after.get((within[0], s)), after.get((within[1], s))
            if not ra or not rb:
                continue
            print("%-16s %s %.3f ms vs %s %.3f ms; draws %.0f vs %.0f; SetPass %.0f vs %.0f" % (
                s, within[0], num(ra, "wall_ms"), within[1], num(rb, "wall_ms"), num(ra, "draw_calls"), num(rb, "draw_calls"), num(ra, "setpass"), num(rb, "setpass")))
            if ra.get("picture") and rb.get("picture"):
                r0, r1 = after.get(("base", s)), after.get(("base_again", s))
                live = live_mask(os.path.join(adir, r0["picture"]), os.path.join(adir, r1["picture"])) if r0 and r1 and r0.get("picture") and r1.get("picture") else None
                print("    picture: " + picture_diff(os.path.join(adir, ra["picture"]), os.path.join(adir, rb["picture"]), live))
        return
    before, bdir = load(args[0], level)
    after, adir = load(args[1], level)
    tot_b = tot_a = 0.0; n = 0
    for key in sorted(set(before) & set(after)):
        rb, ra = before[key], after[key]
        if not pictures_only:
            wb, wa = num(rb, "wall_ms"), num(ra, "wall_ms")
            print("%-20s %-16s wall %.3f -> %.3f ms (%+.1f %%); draws %.0f -> %.0f; SetPass %.0f -> %.0f; triangles %.0f -> %.0f" % (
                key[0], key[1], wb, wa, (wa - wb) / wb * 100 if wb else 0, num(rb, "draw_calls"), num(ra, "draw_calls"),
                num(rb, "setpass"), num(ra, "setpass"), num(rb, "triangles"), num(ra, "triangles")))
            if key[0] == "base":
                tot_b += wb; tot_a += wa; n += 1
        if rb.get("picture") and ra.get("picture"):
            pb, pa = os.path.join(bdir, rb["picture"]), os.path.join(adir, ra["picture"])
            if os.path.exists(pb) and os.path.exists(pa):
                live = None
                r0, r1 = before.get(("base", key[1])), before.get(("base_again", key[1]))
                if r0 and r1 and r0.get("picture") and r1.get("picture"):
                    live = live_mask(os.path.join(bdir, r0["picture"]), os.path.join(bdir, r1["picture"]))
                # across runs, the objects that move or settle are masked too (both runs' masks)
                live = union(live, dyn_mask(bdir, level, key[1]), dyn_mask(adir, level, key[1]))
                print("    picture %s/%s: %s" % (key[0], key[1], picture_diff(pb, pa, live)))
    if n:
        print("base, mean over %d spots: %.3f -> %.3f ms (%+.1f %%)" % (n, tot_b / n, tot_a / n, (tot_a - tot_b) / tot_b * 100))


if __name__ == "__main__":
    main()

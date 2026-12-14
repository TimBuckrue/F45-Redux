"""Offline previews made from the cache itself (so they also prove the cache reads back): a software top-down render
of the geometry, the collider layout with the spawn / kiosk / target markers, and a texture contact sheet.
They are derived from H3VR content: they stay in the cache folder and are never distributed."""
import json
import math
import os
import struct

import texture2ddecoder
from PIL import Image, ImageDraw

from . import meshes as MS
from . import textures as T
from . import umath

SURF_COL = {"Concrete_Solid": (150, 150, 150), "Sand_Solid": (200, 170, 100), "WoodSpruce_Solid": (140, 90, 40),
            "WoodSpruce_48mm": (190, 120, 60), "WoodSpruce_96mm": (160, 100, 50), "ArmorSteel500_9_5mm": (90, 160, 255),
            "MildSteel_10mm": (60, 120, 200), "Air": (255, 255, 255), None: (255, 0, 255)}


def tex_mean(cache, t):
    """mean color of a cached texture (from a small mip)"""
    buf = open(os.path.join(cache, t["file"]), "rb").read()
    h = T.read_f45t(buf)
    fmt, w, hh, mips, data = h["format"], h["width"], h["height"], h["mips"], h["data"]
    lvl = 0
    while lvl + 1 < mips and max(w >> lvl, hh >> lvl) > 32:
        lvl += 1
    off = T.chain_size(fmt, w, hh, lvl)
    lw, lh = max(1, w >> lvl), max(1, hh >> lvl)
    d = data[off:off + T.level_size(fmt, lw, lh)]
    try:
        img = T.decode_level(fmt, d, max(4, lw) if fmt in T.BLOCK else lw, max(4, lh) if fmt in T.BLOCK else lh)
    except Exception:
        return (128, 128, 128, 255), None
    small = img.resize((1, 1), Image.BOX).getpixel((0, 0))
    return small, img


def material_colors(cache, scene):
    tcache = {}
    out = []
    for m in scene["materials"]:
        c = (150, 150, 150)
        if m["base"] >= 0:
            t = scene["textures"][m["base"]]
            if t["id"] not in tcache:
                tcache[t["id"]] = tex_mean(cache, t)[0]
            px = tcache[t["id"]]
            c = tuple(int(px[k] * min(2.0, m["color"][k])) for k in range(3))
        else:
            c = tuple(int(255 * min(1.0, m["color"][k])) for k in range(3))
        if m.get("fallback"):
            c = (255, 0, 255)
        out.append(c)
    return out


def load_meshes(cache, scene, ids):
    res = {}
    with open(os.path.join(cache, "meshes.bin"), "rb") as f:
        for i in sorted(ids):
            m = scene["meshes"][i]
            f.seek(m["off"])
            res[i] = (m, MS.unpack(f.read(m["len"]), m["v"], m["flags"], m["i"]))
    return res


def top_down(cache, scene, variant_bit, center, extent, px, path, title_log=None):
    mcol = material_colors(cache, scene)
    rs = [r for r in scene["renderers"] if r["mask"] & variant_bit and r["mesh"] >= 0 and r["space"] == "world"
          and (not r.get("lod") or r["lod"][1] == 0)]
    meshes = load_meshes(cache, scene, {r["mesh"] for r in rs})
    tris = []
    x0, z0 = center[0] - extent / 2, center[1] - extent / 2
    s = px / extent
    for r in rs:
        m, u = meshes[r["mesh"]]
        b = m["bounds"]
        if b[3] < x0 or b[0] > x0 + extent or b[5] < z0 or b[2] > z0 + extent:
            continue
        P = u["pos"]
        idx = u["idx"]
        for si, (st, cnt) in enumerate(m["sub"]):
            mi = r["mats"][si] if si < len(r["mats"]) else (r["mats"][-1] if r["mats"] else -1)
            col = mcol[mi] if mi >= 0 else (255, 0, 255)
            for k in range(st, st + cnt - 2, 3):
                a, bb, c = P[idx[k]], P[idx[k + 1]], P[idx[k + 2]]
                e1 = (bb[0] - a[0], bb[1] - a[1], bb[2] - a[2])
                e2 = (c[0] - a[0], c[1] - a[1], c[2] - a[2])
                n = (e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0])
                ln = math.sqrt(n[0] ** 2 + n[1] ** 2 + n[2] ** 2) or 1
                shade = 0.45 + 0.55 * abs(n[1] / ln)
                y = max(a[1], bb[1], c[1])
                pts = [((v[0] - x0) * s, (z0 + extent - v[2]) * s) for v in (a, bb, c)]
                tris.append((y, pts, tuple(int(cc * shade) for cc in col)))
    tris.sort(key=lambda t: t[0])
    img = Image.new("RGB", (px, px), (20, 24, 30))
    dr = ImageDraw.Draw(img)
    for y, pts, col in tris:
        dr.polygon(pts, fill=col)
    img.save(path)
    return len(tris)


def colliders_map(cache, scene, variant_bit, center, extent, px, path):
    x0, z0 = center[0] - extent / 2, center[1] - extent / 2
    s = px / extent
    img = Image.new("RGB", (px, px), (16, 16, 20))
    dr = ImageDraw.Draw(img)

    def P(x, z):
        return ((x - x0) * s, (z0 + extent - z) * s)

    mesh_ids = {c["mesh"] for c in scene["colliders"] if c["type"] == "mesh" and c["mask"] & variant_bit and not c.get("body_path")}
    meshes = load_meshes(cache, scene, mesh_ids)
    for c in scene["colliders"]:
        if not c["mask"] & variant_bit or c.get("body_path"):
            continue
        col = SURF_COL.get(c.get("surface"), (255, 0, 255))
        if c["type"] == "mesh":
            m, u = meshes[c["mesh"]]
            mat = umath.trs(c["pos"], c["rot"], c["scale"])
            pts = [umath.point(mat, p) for p in u["pos"]]
            idx = u["idx"]
            for k in range(0, len(idx) - 2, 3):
                tri = [P(pts[idx[k + j]][0], pts[idx[k + j]][2]) for j in range(3)]
                dr.polygon(tri, outline=tuple(v // 2 for v in col))
        elif c["type"] == "box":
            mat = umath.trs(c["pos"], c["rot"], c["scale"])
            cx, cy, cz = c["center"]
            hx, hy, hz = [v / 2 for v in c["size"]]
            corners = [umath.point(mat, (cx + sx * hx, cy, cz + sz * hz)) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
            dr.polygon([P(p[0], p[2]) for p in corners], outline=col)
        else:
            mat = umath.trs(c["pos"], c["rot"], c["scale"])
            p = umath.point(mat, c["center"])
            r = c["radius"] * max(abs(v) for v in c["scale"]) * s
            q = P(p[0], p[2])
            dr.ellipse([q[0] - r, q[1] - r, q[0] + r, q[1] + r], outline=col)
    pts = scene["points"]
    if "spawn" in pts:
        sp = pts["spawn"]
        q = P(sp["pos"][0], sp["pos"][2])
        f = sp["forward"]
        dr.ellipse([q[0] - 6, q[1] - 6, q[0] + 6, q[1] + 6], fill=(0, 255, 0))
        dr.line([q, P(sp["pos"][0] + f[0] * 2, sp["pos"][2] + f[2] * 2)], fill=(0, 255, 0), width=3)
    if "kiosk" in pts:
        k = pts["kiosk"]
        if "bounds" in k:
            b = k["bounds"]
            dr.rectangle([P(b[0], b[5]), P(b[3], b[2])], outline=(255, 60, 60), width=2)
        q = P(k["pos"][0], k["pos"][2])
        f = k["forward"]
        dr.line([q, P(k["pos"][0] + f[0] * 1.5, k["pos"][2] + f[2] * 1.5)], fill=(255, 60, 60), width=3)
    for t in pts.get("targets", []):
        q = P(t["pos"][0], t["pos"][2])
        dr.rectangle([q[0] - 4, q[1] - 4, q[0] + 4, q[1] + 4], fill=(255, 230, 0))
    for vname, envd in scene["environment"].items():
        for L in envd.get("lights", []):
            if L["type"] in ("spot", "point"):
                q = P(L["pos"][0], L["pos"][2])
                dr.ellipse([q[0] - 5, q[1] - 5, q[0] + 5, q[1] + 5], outline=(0, 255, 255), width=2)
    # legend
    y = 8
    for name, col in SURF_COL.items():
        dr.rectangle([8, y, 20, y + 12], fill=col)
        dr.text((26, y), str(name), fill=(230, 230, 230))
        y += 16
    dr.text((8, y + 4), "green: spawn  red: H3VR kiosk (Vendo)  yellow: steel plates  cyan: night light", fill=(230, 230, 230))
    img.save(path)


def contact_sheet(cache, scene, path, cell=128, cols=12):
    texs = scene["textures"]
    rows = (len(texs) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * cell, rows * (cell + 14)), (30, 30, 30))
    dr = ImageDraw.Draw(sheet)
    for i, t in enumerate(texs):
        _, img = tex_mean(cache, t)
        if img is None:
            continue
        img = img.transpose(Image.FLIP_TOP_BOTTOM).convert("RGB").resize((cell, cell))
        x, y = (i % cols) * cell, (i // cols) * (cell + 14)
        sheet.paste(img, (x, y))
        dr.text((x + 2, y + cell), "%d %s" % (t["id"], t["name"][:16]), fill=(220, 220, 220))
    sheet.save(path, quality=85)


def thrower_panel(cache, scene, path, ppu=1.6):
    """H3VR's clay-thrower panel as the cache describes it (layout, sprites, labels in H3VR's fonts), drawn flat in its
    starting state (nothing scanned: START / START NOW / STOP hidden, the scanned-object label empty)"""
    from PIL import ImageFont
    fl = (scene.get("breakables") or {}).get("flinger")
    if not fl:
        return 0
    texs = {t["id"]: t for t in scene["textures"]}
    cache_img = {}

    def tex_image(tid):
        if tid not in cache_img:
            t = texs[tid]
            with open(os.path.join(cache, t["file"]), "rb") as f:
                h = T.read_f45t(f.read())
            cache_img[tid] = T.decode_level(h["format"], h["data"][:T.level_size(h["format"], h["width"], h["height"])],
                                            h["width"], h["height"]).transpose(Image.FLIP_TOP_BOTTOM)
        return cache_img[tid]

    nodes = fl["nodes"]
    hidden = {fl["fields"].get(k, -1) for k in ("BTN_Start", "BTN_StartNow", "BTN_Stop")}
    cw, ch = fl["canvas"]["size"]
    W, H = int(cw * ppu), int(ch * ppu)
    img = Image.new("RGBA", (W, H), (30, 34, 30, 255))
    # each node: (origin x, y of its pivot in canvas units, center-origin, y up; scale; width, height)
    geo = {0: (0.0, 0.0, 1.0, cw, ch, fl["canvas"]["pivot"])}
    shown = {0: True}
    for i, n in enumerate(nodes):
        if i == 0:
            continue
        px_, py_, ps, pw, ph, ppiv = geo[n["parent"]]
        # parent rect in its own units (pivot at 0): left = -pw*pivx
        l, b = -pw * ppiv[0], -ph * ppiv[1]
        ax0, ay0 = l + pw * n["anchorMin"][0], b + ph * n["anchorMin"][1]
        ax1, ay1 = l + pw * n["anchorMax"][0], b + ph * n["anchorMax"][1]
        w, h = ax1 - ax0 + n["sizeDelta"][0], ay1 - ay0 + n["sizeDelta"][1]
        # anchoredPosition: pivot relative to the anchors' reference point (pivot-weighted)
        rx = ax0 + (ax1 - ax0) * n["pivot"][0] + n["anchoredPosition"][0]
        ry = ay0 + (ay1 - ay0) * n["pivot"][1] + n["anchoredPosition"][1]
        s = ps * n["scale"][0]
        geo[i] = (px_ + rx * ps, py_ + ry * ps, s, w, h, n["pivot"])
        shown[i] = shown[n["parent"]] and n["active"] and i not in hidden
    draw = ImageDraw.Draw(img)
    fonts = {}
    for i, n in enumerate(nodes):
        if i == 0 or not shown[i]:
            continue
        x, y, s, w, h, piv = geo[i]
        x0, y1 = x - w * piv[0] * s, y + h * (1 - piv[1]) * s          # top-left in canvas units (y up)
        X0, Y0 = int(W / 2 + x0 * ppu), int(H / 2 - y1 * ppu)
        WW, HH = max(1, int(w * s * ppu)), max(1, int(h * s * ppu))
        im = n.get("image")
        if im and im.get("enabled", True) and im["sprite"] >= 0:
            sp = fl["sprites"][im["sprite"]]
            src = tex_image(sp["texture"])
            rx, ry, rw, rh = sp["rect"]
            crop = src.crop((int(rx), int(src.height - ry - rh), int(rx + rw), int(src.height - ry)))
            if im["type"] == 1:      # sliced: corners kept at border x (reference ppu / sprite ppu) canvas units
                bl, bb, br, bt = sp["border"]
                k = fl["canvas"]["referencePixelsPerUnit"] / sp["ppu"] * s * ppu
                out = Image.new("RGBA", (WW, HH))
                xs = [0, bl, rw - br, rw]; ys = [0, bt, rh - bb, rh]
                dx = [0, int(bl * k), WW - int(br * k), WW]; dy = [0, int(bt * k), HH - int(bb * k), HH]
                for a in range(3):
                    for c in range(3):
                        if dx[a + 1] > dx[a] and dy[c + 1] > dy[c] and xs[a + 1] > xs[a] and ys[c + 1] > ys[c]:
                            piece = crop.crop((int(xs[a]), int(ys[c]), int(xs[a + 1]), int(ys[c + 1]))).resize((dx[a + 1] - dx[a], dy[c + 1] - dy[c]))
                            out.paste(piece, (dx[a], dy[c]))
            else:
                out = crop.resize((WW, HH))
            col = im["color"]
            r_, g_, b_, a_ = out.split()
            out = Image.merge("RGBA", (r_.point(lambda v: int(v * col[0])), g_.point(lambda v: int(v * col[1])),
                                       b_.point(lambda v: int(v * col[2])), a_.point(lambda v: int(v * col[3]))))
            img.alpha_composite(out, (X0, Y0)) if X0 >= 0 and Y0 >= 0 else img.paste(out, (X0, Y0), out)
        t = n.get("text")
        if t and t.get("enabled", True) and t["text"] and i != fl["fields"].get("LBL_ScannedObject"):
            fk = (t["font"], int(t["size"] * s * ppu))
            if fk not in fonts:
                fonts[fk] = ImageFont.truetype(os.path.join(cache, fl["fonts"][t["font"]]["file"]), max(6, fk[1]))
            f = fonts[fk]
            bx = draw.textbbox((0, 0), t["text"], font=f)
            tw, th = bx[2] - bx[0], bx[3] - bx[1]
            ha, va = t["align"] % 3, t["align"] // 3
            tx = X0 + (0 if ha == 0 else (WW - tw) // 2 if ha == 1 else WW - tw) - bx[0]
            ty = Y0 + (0 if va == 0 else (HH - th) // 2 if va == 1 else HH - th) - bx[1]
            c = t["color"]
            draw.text((tx, ty), t["text"], font=f, fill=tuple(int(v * 255) for v in c))
    img.convert("RGB").save(path)
    return len(nodes)

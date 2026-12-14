"""Terrain "bake": H3VR's ground uses Alloy's Vertex Blend shader (four tiled splat textures mixed by vertex colors),
which has no counterpart among H3VR2's shaders. For each such renderer the extractor renders the blended albedo into
one texture laid out in world X/Z over the renderer's footprint, and gives the mesh a matching UV0, so a plain
Footlong Standard material shows the same mix. Everything here is Pillow (C speed) plus a small pure-Python
rasterizer for the vertex weights; no numpy."""
import math

from PIL import Image, ImageChops

from . import textures as T


def fit_affine(xz, uv):
    """least squares uv = [a b c; d e f] . [x z 1]; returns (coeffs, rms error in uv units)"""
    n = len(xz)
    if n < 3:
        return None, 0.0
    sxx = sxz = szz = sx = sz = 0.0
    for x, z in xz:
        sxx += x * x
        sxz += x * z
        szz += z * z
        sx += x
        sz += z
    M = [[sxx, sxz, sx], [sxz, szz, sz], [sx, sz, float(n)]]

    def solve(b):
        a = [row[:] + [b[i]] for i, row in enumerate(M)]
        for c in range(3):
            p = max(range(c, 3), key=lambda r: abs(a[r][c]))
            a[c], a[p] = a[p], a[c]
            if abs(a[c][c]) < 1e-12:
                return [0.0, 0.0, 0.0]
            for r in range(3):
                if r != c:
                    f = a[r][c] / a[c][c]
                    for k in range(c, 4):
                        a[r][k] -= f * a[c][k]
        return [a[i][3] / a[i][i] for i in range(3)]

    coeffs = []
    for comp in range(2):
        b = [0.0, 0.0, 0.0]
        for (x, z), t in zip(xz, uv):
            v = t[comp]
            b[0] += x * v
            b[1] += z * v
            b[2] += v
        coeffs.append(solve(b))
    err = 0.0
    for (x, z), t in zip(xz, uv):
        for comp in range(2):
            a, b_, c = coeffs[comp]
            err += (a * x + b_ * z + c - t[comp]) ** 2
    return coeffs, math.sqrt(err / (2 * n))


def raster_weights(md, rect, res, channels=4):
    """rasterize vertex colors (barycentric) over the XZ rect onto res x res grids; returns list of `channels` lists of
    floats (row-major, row 0 = z min) and a coverage mask"""
    x0, z0, W, D = rect
    grids = [[0.0] * (res * res) for _ in range(channels)]
    cover = bytearray(res * res)
    P = md.pos
    C = md.col
    sx = res / W
    sz = res / D
    for lst in md.subs:
        for i in range(0, len(lst) - 2, 3):
            ia, ib, ic = lst[i], lst[i + 1], lst[i + 2]
            ax, az = (P[ia][0] - x0) * sx, (P[ia][2] - z0) * sz
            bx, bz = (P[ib][0] - x0) * sx, (P[ib][2] - z0) * sz
            cx, cz = (P[ic][0] - x0) * sx, (P[ic][2] - z0) * sz
            den = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz)
            if abs(den) < 1e-12:
                continue
            minx = max(0, int(math.floor(min(ax, bx, cx))))
            maxx = min(res - 1, int(math.ceil(max(ax, bx, cx))))
            minz = max(0, int(math.floor(min(az, bz, cz))))
            maxz = min(res - 1, int(math.ceil(max(az, bz, cz))))
            ca, cb, cc = C[ia], C[ib], C[ic]
            for pz in range(minz, maxz + 1):
                fz = pz + 0.5
                for px in range(minx, maxx + 1):
                    fx = px + 0.5
                    wa = ((bz - cz) * (fx - cx) + (cx - bx) * (fz - cz)) / den
                    wb = ((cz - az) * (fx - cx) + (ax - cx) * (fz - cz)) / den
                    wc = 1.0 - wa - wb
                    if wa < -1e-4 or wb < -1e-4 or wc < -1e-4:
                        continue
                    k = pz * res + px
                    cover[k] = 1
                    for ch in range(channels):
                        grids[ch][k] = wa * ca[ch] + wb * cb[ch] + wc * cc[ch]
    # fill holes with the mean of the covered texels (keeps the edges and the mips from going black)
    n = sum(cover)
    if n:
        for ch in range(channels):
            g = grids[ch]
            mean = sum(g[k] for k in range(res * res) if cover[k]) / n
            for k in range(res * res):
                if not cover[k]:
                    g[k] = mean
    return grids, cover


def _mask(vals, res):
    b = bytes(max(0, min(255, int(v * 255 + 0.5))) for v in vals)
    return Image.frombytes("L", (res, res), b)


def tiled_layer(img, coeffs, tiling, offset, rect, out_res):
    """the splat texture sampled at uv(x, z) * tiling + offset for every output texel; img in Unity row order"""
    x0, z0, W, D = rect
    (a, b, c), (d, e, f) = coeffs
    tu, tv = tiling
    ou, ov = offset
    # tiled uv as a function of the output pixel (X, Y): U = a' X + b' Y + c'
    pxw, pzw = W / out_res, D / out_res
    A = [a * pxw * tu, b * pzw * tu, (a * (x0 + 0.5 * pxw) + b * (z0 + 0.5 * pzw) + c) * tu + ou]
    B = [d * pxw * tv, e * pzw * tv, (d * (x0 + 0.5 * pxw) + e * (z0 + 0.5 * pzw) + f) * tv + ov]
    corners = [(0, 0), (out_res, 0), (0, out_res), (out_res, out_res)]
    us = [A[0] * X + A[1] * Y + A[2] for X, Y in corners]
    vs = [B[0] * X + B[1] * Y + B[2] for X, Y in corners]
    umin, umax = math.floor(min(us)), math.ceil(max(us))
    vmin, vmax = math.floor(min(vs)), math.ceil(max(vs))
    # texels per repeat so the tiled image has about the output's density
    du = math.hypot(A[0], A[1])
    tile_px = int(max(8, min(img.size[0], round(1.0 / max(du, 1e-9)))))
    tile = img.convert("RGB").resize((tile_px, tile_px), Image.LANCZOS)
    nu, nv = int(umax - umin), int(vmax - vmin)
    if nu * tile_px > 16384 or nv * tile_px > 16384:
        tile_px = max(4, int(16384 / max(nu, nv)))
        tile = img.convert("RGB").resize((tile_px, tile_px), Image.LANCZOS)
    big = Image.new("RGB", (nu * tile_px, nv * tile_px))
    for i in range(nu):
        for j in range(nv):
            big.paste(tile, (i * tile_px, j * tile_px))
    # input pixel = ((U - umin) * tile_px, (V - vmin) * tile_px)
    data = (A[0] * tile_px, A[1] * tile_px, (A[2] - umin) * tile_px,
            B[0] * tile_px, B[1] * tile_px, (B[2] - vmin) * tile_px)
    return big.transform((out_res, out_res), Image.AFFINE, data, resample=Image.BILINEAR)


def tint(img, rgb):
    r, g, b = [max(0, min(255, int(c * 255 + 0.5))) for c in rgb[:3]]
    return ImageChops.multiply(img, Image.new("RGB", img.size, (r, g, b)))


def bake_vertex_blend(md, layers, out_res, weight_res, log):
    """md: world-space MeshData with colors and uv0/uv1; layers: up to 4 dicts(image, uv ('uv0'|'uv1'), tiling, offset,
    tint). Returns (Unity-row-order RGB image, rect, report)"""
    xs = [p[0] for p in md.pos]
    zs = [p[2] for p in md.pos]
    pad = 0.5
    x0, x1, z0, z1 = min(xs) - pad, max(xs) + pad, min(zs) - pad, max(zs) + pad
    rect = (x0, z0, x1 - x0, z1 - z0)
    rep = {"rect": [round(v, 3) for v in rect], "res": out_res, "layers": []}
    xz = [(p[0], p[2]) for p in md.pos]
    fits = {}
    for ch in ("uv0", "uv1"):
        uv = getattr(md, ch)
        if uv:
            fits[ch] = fit_affine(xz, uv)
    grids, cover = raster_weights(md, rect, weight_res, channels=min(4, len(layers)))
    imgs = []
    for li, L in enumerate(layers):
        coeffs, rms = fits.get(L["uv"], fits.get("uv0", (None, 0)))
        if coeffs is None:
            raise ValueError("no uv for layer %d" % li)
        lay = tiled_layer(L["image"], coeffs, L["tiling"], L["offset"], rect, out_res)
        lay = tint(lay, L["tint"])
        imgs.append(lay)
        rep["layers"].append({"uv": L["uv"], "tiling": L["tiling"], "affine_rms_tiles": round(rms * max(L["tiling"]), 4)})
    # cumulative normalized blend: result = layer0; for i>0: result = lerp(result, layer_i, w_i / sum(w_0..w_i))
    res = imgs[0]
    acc = list(grids[0])
    for i in range(1, len(imgs)):
        gi = grids[i]
        m = []
        for k in range(len(acc)):
            s = acc[k] + gi[k]
            m.append(gi[k] / s if s > 1e-6 else 0.0)
            acc[k] = s
        mask = _mask(m, weight_res).resize((out_res, out_res), Image.BILINEAR)
        res = Image.composite(imgs[i], res, mask)
    share = [sum(g) / len(g) for g in grids]
    rep["mean_weights"] = [round(s, 3) for s in share]
    rep["coverage"] = round(sum(cover) / len(cover), 3)
    return res, rect, rep


def planar_uv(md, rect):
    x0, z0, W, D = rect
    md.uv0 = [((p[0] - x0) / W, (p[2] - z0) / D) for p in md.pos]
    md.tan = None


def mean_color(img):
    small = img.convert("RGB").resize((16, 16), Image.BOX)
    px = list(small.getdata())
    return [sum(p[c] for p in px) / (255.0 * len(px)) for c in range(3)]


def bake_single(md, layer, out_res):
    """one tiled, tinted texture rendered over the mesh's X/Z footprint (H3VR's outer ground ring), so it shares the
    inner rings' material path exactly. Returns (Unity-row-order RGB image, rect, report)"""
    xs = [p[0] for p in md.pos]
    zs = [p[2] for p in md.pos]
    pad = 0.5
    x0, x1, z0, z1 = min(xs) - pad, max(xs) + pad, min(zs) - pad, max(zs) + pad
    rect = (x0, z0, x1 - x0, z1 - z0)
    uv = getattr(md, layer["uv"])
    coeffs, rms = fit_affine([(p[0], p[2]) for p in md.pos], uv)
    img = tint(tiled_layer(layer["image"], coeffs, layer["tiling"], layer["offset"], rect, out_res), layer["tint"])
    return img, rect, {"rect": [round(v, 3) for v in rect], "res": out_res,
                       "layers": [{"uv": layer["uv"], "tiling": layer["tiling"], "affine_rms_tiles": round(rms * max(layer["tiling"]), 4)}]}


# ------------------------------------------------------------------------------- ground detail (revision 2.0)
# Footlong Standard has one tiling slot besides the base map: _DetailMap (its own _ST, UV0 or UV1, multiplied by
# _DetailScale; H3VR2's walls use a gray map with scale about 2). The baked ground keeps the low-frequency blend; each
# triangle's dominant H3VR layer adds its own texture's fine structure through a detail map: the layer's luminance
# divided by its blur at the bake's texel size (so the bake's own content is not doubled), stored around 0.5.

def _fmath(expr, **imgs):
    from PIL import ImageMath
    return ImageMath.lambda_eval(expr, **imgs)


def detail_texture(img, texels_per_tile):
    """high-pass luminance of a layer texture (Unity row order) as a gray sRGB image whose linear value is 0.5 x the
    local contrast ratio; None when the bake is already as dense as the texture"""
    w, h = img.size
    s = int(round(texels_per_tile))
    if s >= w // 2 or s < 2:
        return None
    lin = _fmath(lambda e: (e["a"] / 255.0) ** 2.2, a=img.convert("L").convert("F"))
    low = lin.resize((s, max(1, int(round(s * h / w)))), Image.BOX).resize((w, h), Image.BILINEAR)
    enc = _fmath(lambda e: e["min"](e["max"](e["a"] / e["max"](e["b"], 0.002) * 0.5, 0.0), 1.0) ** (1 / 2.2) * 255.0,
                 a=lin, b=low)
    g = enc.convert("L")
    return Image.merge("RGB", (g, g, g))


def tiles_per_meter(md, uv):
    coeffs, rms = fit_affine([(p[0], p[2]) for p in md.pos], uv)
    if coeffs is None:
        return None
    (a, b, c), (d, e, f) = coeffs
    return (math.hypot(a, b) + math.hypot(d, e)) * 0.5


def dominant_split(md, orig_uv, layers, keep_colors=False):
    """split md's triangles by dominant layer (vertex color channel i = layer i); vertices are copied per group and get
    uv1_out = the layer's own tiled uv. Returns [(sub index, layer index)] in the new submesh order."""
    n = len(layers)
    groups = {}
    order = []
    for si, lst in enumerate(md.subs):
        for i in range(0, len(lst) - 2, 3):
            tri = lst[i:i + 3]
            L = 0
            if md.col and n > 1:
                w = [sum(md.col[v][c] for v in tri) for c in range(min(4, n))]
                L = max(range(len(w)), key=w.__getitem__)
            k = (si, L)
            if k not in groups:
                groups[k] = []
                order.append(k)
            groups[k].extend(tri)
    pos, nrm, uv0, uv1, subs, wcol, lay = [], [], [], [], [], [], []
    for k in order:
        L = layers[k[1]]
        src = orig_uv.get(L["uv"]) or orig_uv.get("uv0")
        tu, tv = L["tiling"]
        ou, ov = L["offset"]
        remap = {}
        idx = []
        for v in groups[k]:
            j = remap.get(v)
            if j is None:
                j = remap[v] = len(pos)
                pos.append(md.pos[v])
                if md.nrm:
                    nrm.append(md.nrm[v])
                uv0.append(md.uv0[v])
                u = src[v] if src else (0.0, 0.0)
                uv1.append((u[0] * tu + ou, u[1] * tv + ov))
                wcol.append(md.col[v] if md.col else None)
                lay.append(k[1])
            idx.append(j)
        subs.append(idx)
    md.pos, md.nrm, md.uv0, md.uv1_out, md.subs = pos, (nrm or None), uv0, uv1, subs
    md.col, md.tan = None, None
    if keep_colors:
        md.col_out = wcol
        md.layer_of = lay
    return order


def tiles_per_meter_cached(layer, md, orig_uv):
    """uv units per meter of the layer's own uv set (before tiling), fitted once per layer"""
    if "uv_per_m" not in layer:
        src = orig_uv.get(layer["uv"]) or orig_uv.get("uv0")
        layer["uv_per_m"] = tiles_per_meter(md, src) if src else None
    return layer["uv_per_m"]


# ------------------------------------------------------------------------------- layered ground (revision 2.2)
# Footlong Standard ships an alpha-tested variant (_ALPHATEST_ON _BASEALPHAMODE_PBRMAP _NORMALMAP: foliage, gibs) but no
# splat or detail-blend one usable here. The ground is drawn as H3VR's layer 0 everywhere (opaque), then layers 3, 2, 1 as
# alpha-tested overlays on the same (finely subdivided) surface. Each overlay texture carries a tiling noise in its alpha
# (rank-equalized, so it is uniform in 0..1); a material's _BaseColor.a = 0.5 / (1 - c) makes a fraction c of it pass the
# 0.5 cutoff, so the visible share of each layer follows H3VR's vertex weights in LEVELS steps, as a fine patchy mix.
LEVELS = 8


def noise_alpha(size, cells, seed):
    """tileable value noise (size x size, 'L'), equalized to a uniform histogram"""
    import random
    rnd = random.Random(seed)
    g = Image.new("L", (cells, cells))
    g.putdata([rnd.randrange(256) for _ in range(cells * cells)])
    big = Image.new("L", (cells * 3, cells * 3))
    for i in range(3):
        for j in range(3):
            big.paste(g, (i * cells, j * cells))
    up = big.resize((size * 3, size * 3), Image.BICUBIC).crop((size, size, size * 2, size * 2))
    h = up.histogram()
    tot = float(sum(h))
    lut, acc = [], 0
    for c in h:
        lut.append(int(min(255, max(0, round((acc + c * 0.5) / tot * 255)))))
        acc += c
    return up.point(lut)


def overlay_alpha(c):
    """material alpha for coverage c (0..1) against cutoff 0.5"""
    return 50.0 if c >= 0.999 else 0.5 / (1.0 - c)


def layered_ground(md, orig_uv, layers, target_edge):
    """subdivide md (triangles longer than target_edge), then build the base (layer 0, every triangle) and overlay
    triangle groups. Returns [(layer, level)] in submesh order; level None = the opaque base."""
    n_l = min(4, len(layers))
    P, Nn, C = md.pos, md.nrm, md.col
    src = {k: v for k, v in orig_uv.items() if v}
    subtris = []          # (pos3, nrm3, w3, uvs3 dict)

    def lerp3(a, b, c, u, v, w):
        return tuple(a[i] * u + b[i] * v + c[i] * w for i in range(len(a)))

    for lst in md.subs:
        for t in range(0, len(lst) - 2, 3):
            ia, ib, ic = lst[t], lst[t + 1], lst[t + 2]
            e = max(math.dist(P[ia], P[ib]), math.dist(P[ib], P[ic]), math.dist(P[ic], P[ia]))
            n = max(1, int(math.ceil(e / target_edge))) if n_l > 1 else 1
            n = min(n, 24)

            def vtx(i, j):
                u, v = i / n, j / n
                w = 1.0 - u - v
                pos = lerp3(P[ia], P[ib], P[ic], w, u, v)
                nr = lerp3(Nn[ia], Nn[ib], Nn[ic], w, u, v) if Nn else (0.0, 1.0, 0.0)
                wt = lerp3(C[ia], C[ib], C[ic], w, u, v) if C else (1.0, 0.0, 0.0, 0.0)
                uvs = {k: lerp3(s[ia], s[ib], s[ic], w, u, v) for k, s in src.items()}
                return pos, nr, wt, uvs

            for i in range(n):
                for j in range(n - i):
                    subtris.append((vtx(i, j), vtx(i + 1, j), vtx(i, j + 1)))
                    if i + j < n - 1:
                        subtris.append((vtx(i + 1, j), vtx(i + 1, j + 1), vtx(i, j + 1)))
    groups, order = {}, []

    def add(key, tri):
        if key not in groups:
            groups[key] = []
            order.append(key)
        groups[key].append(tri)

    for tri in subtris:
        add((0, None), tri)
        if n_l < 2:
            continue
        w = [sum(v[2][c] for v in tri) / 3.0 for c in range(n_l)]
        s = sum(w) or 1.0
        w = [x / s for x in w]
        rest = 1.0
        for k in range(n_l - 1, 0, -1):          # top layer first: c_k = w_k / (share not yet covered above)
            c = w[k] / rest if rest > 1e-4 else 0.0
            rest = max(0.0, rest - w[k])
            q = int(round(min(1.0, max(0.0, c)) * LEVELS))
            if q > 0:
                add((k, q), tri)
    pos, nrm, uv0, subs = [], [], [], []
    for key in order:
        L = layers[key[0]]
        tu, tv = L["tiling"]
        ou, ov = L["offset"]
        lift = 0.0015 * key[0]
        idx = []
        for tri in groups[key]:
            for (p, nr, wt, uvs) in tri:
                ln = math.sqrt(sum(x * x for x in nr)) or 1.0
                nn = tuple(x / ln for x in nr)
                pos.append(tuple(p[i] + nn[i] * lift for i in range(3)))
                nrm.append(nn)
                u = uvs.get(L["uv"]) or uvs.get("uv0") or (0.0, 0.0)
                uv0.append((u[0] * tu + ou, u[1] * tv + ov))
                idx.append(len(pos) - 1)
        subs.append(idx)
    md.pos, md.nrm, md.uv0, md.subs = pos, nrm, uv0, subs
    md.col, md.tan, md.uv1_out, md.col_out = None, None, None, None
    md.recalc_tan = True
    return order

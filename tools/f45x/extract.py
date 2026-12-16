"""The extraction itself: both Friendly 45 scenes -> one cache (shared content stored once, per-variant masks)."""
import json
import zlib
import math
import os
import struct
import time

from PIL import Image

from . import FORMAT_VERSION, EXTRACTOR_VERSION
from . import env as E
from . import materials as M
from . import meshes as MS
from . import scene as S
from . import source as SRC
from . import terrain as TR
from . import textures as T
from . import umath

DAY, NIGHT = 1, 2

# Subtrees that are not level content: H3VR's player rig, its item spawner kiosk (the Vendo replaces it), its own
# managers and helpers. Matched against the first path element (the scene root object's name).
EXCLUDE_ROOTS = ("[CameraRig]Fixed", "ItemSpawnerPanelV2", "[BullshotCamera]", "_ReverbSystem", "_AIManager",
                 "[SceneSettings_Hickock45]", "_AmbientAudio")
EXCLUDE_PREFIX = ("SpawnRefeg",)
# subtrees H3VR ships switched off that are brought back: the steel target stands (two large diamonds, two small
# diamonds, two tombstones A, two tombstones B, ... on hangers). Only the stand roots themselves are off in H3VR.
INCLUDE_INACTIVE = ("SteelTargets/",)
# ground pieces with a plain (one-texture) material that are baked like the blended ones, so all ground matches
PLAIN_GROUND = ("HickockRangeGround_OuterRing/",)

# H3VR PMat (PMaterialDefinition / MatDef) -> H3VR2 SurfaceMaterialDef name (looked up at runtime by name; the plugin
# falls back to Concrete_Solid if a name is missing). Authored by hand for this level's materials.
SURFACES = {
    ("PMat_Steel", "Armor_Thin"): "ArmorSteel500_9_5mm",
    ("PMat_Steel", None): "MildSteel_10mm",
    ("PMat_Granite", "Solid_Concrete"): "Concrete_Solid",
    ("PMat_Granite", None): "Concrete_Solid",
    (None, "Solid_Concrete"): "Concrete_Solid",
    ("PMat_Wood", "Wall_WoodThin"): "WoodSpruce_48mm",
    ("PMat_Wood", "Wall_WoodThick"): "WoodSpruce_96mm",
    (None, "Wall_WoodThick"): "WoodSpruce_96mm",
    ("PMat_Wood", "Melee_Wood"): "WoodSpruce_48mm",
    ("PMat_Wood", None): "WoodSpruce_Solid",
    ("PMat_Dirt", "Ground_Grass"): "Sand_Solid",
    ("PMat_Dirt", "Ground_Dirt"): "Sand_Solid",
    ("PMat_Dirt", None): "Sand_Solid",
    ("PMat_Air", None): "Air",
    (None, "Metal_Sheet"): "MildSteel_10mm",
    ("PMat_SodaCanFull", None): "MildSteel_10mm",
}


def surface_name(pm):
    if pm is None:
        return None
    if pm in SURFACES:
        return SURFACES[pm]
    if (pm[0], None) in SURFACES:
        return SURFACES[(pm[0], None)]
    if (None, pm[1]) in SURFACES:
        return SURFACES[(None, pm[1])]
    return None


def guess_surface(path):
    """colliders without a PMat (mostly tree trunks and the distant hills): by their object names"""
    p = path.lower().split("/")[-1]
    if any(k in p for k in ("standee", "hotdog", "soldier")):
        return "WoodSpruce_48mm"
    if any(k in p for k in ("chain", "steel", "metal", "plate", "sodacan", "can_", "gong", "rod", "table", "bin", "flinger")):
        return "MildSteel_10mm"
    if any(k in p for k in ("pine", "tree", "log", "stump", "fir_", "poplar", "birch", "wood")):
        return "WoodSpruce_Solid"
    if any(k in p for k in ("ground", "terrain", "dcphys", "launcher_ground", "dirt")):
        return "Sand_Solid"
    return "Concrete_Solid"


def r6(v):
    return [round(float(x), 6) for x in v]


class Extractor:
    def __init__(self, install, out, opts, log):
        self.install, self.out, self.opts, self.log = install, out, opts, log
        self.report = {"warnings": []}
        self.mcache = MS.MeshCache()
        self.mesh_index = []          # dicts
        self.mesh_by_hash = {}
        self.mesh_blobs = []          # (offset, bytes) pending
        self.mesh_off = 0
        self.materials = []
        self.mat_by_src = {}
        self.renderers = []
        self.rend_by_key = {}
        self.colliders = []
        self.coll_by_key = {}
        self.lodgroups = []
        self.lod_by_key = {}
        self.bodies = []
        self.body_by_path = {}
        self.bake_cache = {}
        self.detail_info = {}         # baked ground material id -> its H3VR layers (for detail maps)
        self.detail_mats = {}         # (baked material id, layer) -> material id with that layer's detail map
        self.detail_tex = {}          # (layer texture, texels per tile) -> texture id (or None)
        self.detail_report = []
        self.ui_tex_users = []        # the clay thrower's panel sprites (flinger.py): {"texture": id}

    def trace(self, msg):
        """breadcrumb for crashes inside the native codecs (written and flushed before the call)"""
        if self.opts.get("trace_file"):
            self.opts["trace_file"].write(msg + "\n")
            self.opts["trace_file"].flush()

    def warn(self, msg):
        self.report["warnings"].append(msg)
        self.log("WARNING: " + msg)

    # ----------------------------------------------------------------------------------------- mesh store
    def store_mesh(self, md, collision=False, keep_uv=True, keep_tangents=True):
        if collision:
            flags, blob, ranges, bnd = MS.pack(md, keep_normals=False, keep_tangents=False, keep_uv=False)
        else:
            flags, blob, ranges, bnd = MS.pack(md, keep_tangents=keep_tangents, keep_uv=keep_uv)
        h = MS.digest(blob)
        if h in self.mesh_by_hash:
            return self.mesh_by_hash[h]
        mid = len(self.mesh_index)
        pad = (-self.mesh_off) % 16
        self.mesh_off += pad
        self.mesh_blobs.append((pad, blob))
        self.mesh_index.append(dict(id=mid, name=md.name, off=self.mesh_off, len=len(blob), v=md.vcount,
                                    i=sum(r[1] for r in ranges), flags=flags, sub=ranges, bounds=r6(bnd), sha1=h,
                                    collision=collision))
        self.mesh_off += len(blob)
        self.mesh_by_hash[h] = mid
        return mid

    # ----------------------------------------------------------------------------------------- level walk
    def live(self, lv, gpid):
        """active in H3VR's scene, or inside a subtree H3VR ships switched off that the port brings back (the steel
        target stands: all of H3VR's steel targets are wanted)"""
        if lv.active(gpid):
            return True
        p = lv.path(gpid)
        if not p.startswith(INCLUDE_INACTIVE):
            return False
        # every switched-off ancestor must be one of the stand roots themselves (their children are on)
        for a in lv.ancestors(gpid):
            if not lv.gos[a].get("m_IsActive", 1):
                ap = lv.path(a)
                if not (ap.count("/") == 1 and ap.startswith(INCLUDE_INACTIVE)):
                    return False
        return True

    def excluded(self, lv, gpid):
        root = lv.path(gpid).split("/")[0]
        return root in EXCLUDE_ROOTS or root.startswith(EXCLUDE_PREFIX)

    def body_of(self, lv, gpid):
        """the nearest ancestor (or self) with a non-kinematic, active Rigidbody: (body game object id) or None"""
        for a in lv.ancestors(gpid):
            rb = lv.component(a, "Rigidbody")
            if rb is not None:
                t = rb.read_typetree()
                if not t["m_IsKinematic"]:
                    return a
                return None
        return None

    def material_for(self, lv, mobj, bake_ctx=None):
        k = lv.key(mobj)
        shader_bake = False
        shn = lv.shader_name(mobj)
        if shn.startswith("Alloy/Vertex Blend") or (bake_ctx is not None and bake_ctx.get("plain")):
            shader_bake = True
        if not shader_bake and k in self.mat_by_src:
            return self.mat_by_src[k]
        if shader_bake and bake_ctx is not None:
            bk = (k, bake_ctx["name"])
            hit = self.bake_cache.get(bk)
            if hit is not None:       # the same terrain piece in the other variant: same texture, same layout
                TR.planar_uv(bake_ctx["md"], hit[1])
                return hit[0]
        hook_state = {}

        def hook(e, mat_obj, mt_, tex, fl, col):
            hook_state.update(dict(entry=e, tex=tex, fl=fl, col=col, shader=shn))

        e = M.classify(lv, mobj, self.reg, bake_hook=hook)
        e["src"] = "%s:%d" % k
        if bake_ctx is not None and bake_ctx.get("plain"):
            self.bake_plain(lv, mobj, e, bake_ctx)
        elif e.get("kind") == "bake":
            if shn.startswith("Alloy/Weighted Blend"):
                self.approx_weighted(lv, mobj, e, hook_state)
            elif bake_ctx is not None:
                self.bake_vertex_blend(lv, mobj, e, hook_state, bake_ctx)
            else:
                e["fallback"] = True
        e["id"] = len(self.materials)
        if "_detail" in e:
            self.detail_info[e["id"]] = e.pop("_detail")
        self.materials.append(e)
        if not shader_bake:
            self.mat_by_src[k] = e["id"]
        elif bake_ctx is not None and "rect" in bake_ctx:
            self.bake_cache[(k, bake_ctx["name"])] = (e["id"], bake_ctx["rect"])
        return e["id"]

    def approx_weighted(self, lv, mobj, e, st):
        """Alloy Weighted Blend (distant ground): its decal texture, tiled as in H3VR, tinted so the mean color matches
        the blend of base color and decal"""
        tex, fl, col = st["tex"], st["fl"], st["col"]
        dt = tex.get("_DecalTex")
        w = fl.get("_DecalWeight", 0.5)
        base_col = col.get("_Color", {"r": .5, "g": .5, "b": .5, "a": 1})
        mt_main = tex.get("_MainTex")
        main_mean = None
        if mt_main is not None:
            mo = lv.res(mt_main["m_Texture"], mobj.assets_file)
            if mo is not None:
                main_mean = TR.mean_color(T.level0_image(mo.read()))
        bc = [base_col["r"], base_col["g"], base_col["b"]]
        if main_mean:
            bc = [bc[i] * main_mean[i] for i in range(3)]
        do = lv.res(dt["m_Texture"], mobj.assets_file) if dt else None
        if do is None:
            e["color"] = bc + [1.0]
            e["notes"] = "weighted blend: base color only"
            return
        dmean = TR.mean_color(T.level0_image(do.read()))
        want = [(1 - w) * bc[i] + w * dmean[i] for i in range(3)]
        e["base"] = self.reg.add(mobj, dt, False)
        e["st"] = M._st(dt)
        e["color"] = [round(min(4.0, want[i] / max(dmean[i], 1e-3)), 4) for i in range(3)] + [1.0]
        e["notes"] = "weighted blend approximated by its decal texture (weight %.2f)" % w

    def bake_plain(self, lv, mobj, e, ctx):
        """H3VR's outer ground ring (Alloy/Core, one tiled grass texture): baked like the inner rings so both use the
        same Footlong material (opaque, no alpha, same roughness) and match in the game"""
        md = ctx["md"]
        mt = lv.tt(mobj)
        tex = {k: v for k, v in mt["m_SavedProperties"]["m_TexEnvs"]}
        col = {k: v for k, v in mt["m_SavedProperties"]["m_Colors"]}
        t = tex.get("_MainTex")
        o = lv.res(t["m_Texture"], mobj.assets_file) if t else None
        if o is None or not md.uv0:
            return
        c = col.get("_Color", {"r": 1, "g": 1, "b": 1})
        layer = dict(image=T.level0_image(o.read()).convert("RGB"), uv="uv0", tiling=(t["m_Scale"]["x"], t["m_Scale"]["y"]),
                     offset=(t["m_Offset"]["x"], t["m_Offset"]["y"]), tint=(c["r"], c["g"], c["b"]),
                     key="%s:%d" % lv.key(o), tname=o.read().m_Name, texenv=t, mobj=mobj, normal=tex.get("_BumpMap"))
        img, rect, rep = TR.bake_single(md, layer, self.opts.get("terrain_res") or 2048)
        TR.planar_uv(md, rect)
        ctx["rect"] = rect
        name = "bake_%s_%s" % (ctx["name"].replace(" ", "_").replace("/", "_"), len(self.materials))
        e.update(base=self.reg.add_generated(name, img, T.DXT1, False), st=[1, 1, 0, 0], normal=-1, pbr=-1, template="PBR",
                 color=[1, 1, 1, 1], orm=[1.0, 0.92, 0.0], kind="bake",
                 notes="single texture baked to %dx%d over %.0f x %.0f m" % (img.size[0], img.size[1], rect[2], rect[3]))
        e["_detail"] = dict(layers=[layer], bake_tpm=0.5 * (img.size[0] / rect[2] + img.size[1] / rect[3]))
        rep["renderer"] = ctx["name"]
        self.report.setdefault("terrain_bakes", []).append(rep)
        self.log(f"  baked {ctx['name']} (one layer): {img.size[0]}x{img.size[1]}, {rect[2]:.0f} x {rect[3]:.0f} m")

    def bake_vertex_blend(self, lv, mobj, e, st, ctx):
        md = ctx["md"]
        tex, fl, col = st["tex"], st["fl"], st["col"]
        layers = []
        for i in range(4):
            t = tex.get("_Splat%d" % i)
            o = lv.res(t["m_Texture"], mobj.assets_file) if t else None
            if o is None:
                continue
            img = T.level0_image(o.read()).convert("RGB")
            uvset = "uv1" if fl.get("_Splat%dUV" % i, 0) >= 0.5 else "uv0"
            tc = col.get("_Splat%dTint" % i, {"r": 1, "g": 1, "b": 1})
            layers.append(dict(image=img, uv=uvset, tiling=(t["m_Scale"]["x"], t["m_Scale"]["y"]),
                               offset=(t["m_Offset"]["x"], t["m_Offset"]["y"]), tint=(tc["r"], tc["g"], tc["b"]),
                               key="%s:%d" % lv.key(o), tname=o.read().m_Name, texenv=t, mobj=mobj, normal=tex.get("_Normal%d" % i)))
        if not layers or not md.col:
            e["fallback"] = True
            e["notes"] = "vertex blend without layers or vertex colors"
            return
        w = max(md.pos[k][0] for k in range(md.vcount)) - min(p[0] for p in md.pos)
        d = max(p[2] for p in md.pos) - min(p[2] for p in md.pos)
        size = max(w, d)
        res = self.opts.get("terrain_res") or (4096 if size < 80 else 2048)
        wres = 512 if size < 80 else 256
        t0 = time.time()
        img, rect, rep = TR.bake_vertex_blend(md, layers, res, wres, self.log)
        TR.planar_uv(md, rect)
        ctx["rect"] = rect
        name = "bake_%s_%s" % (ctx["name"].replace(" ", "_").replace("/", "_"), len(self.materials))
        e["base"] = self.reg.add_generated(name, img, T.DXT1, False)
        e["st"] = [1, 1, 0, 0]
        e["normal"] = -1
        e["template"] = "PBR"
        e["notes"] = "vertex blend baked to %dx%d over %.0f x %.0f m" % (res, res, rect[2], rect[3])
        e["_detail"] = dict(layers=layers, bake_tpm=0.5 * (res / rect[2] + res / rect[3]))
        rep["seconds"] = round(time.time() - t0, 1)
        rep["renderer"] = ctx["name"]
        self.report.setdefault("terrain_bakes", []).append(rep)
        self.log(f"  baked {ctx['name']}: {res}x{res}, {rect[2]:.0f} x {rect[3]:.0f} m, weights {rep['mean_weights']}, "
                 f"uv fit {[l['affine_rms_tiles'] for l in rep['layers']]} tiles, {rep['seconds']} s")
        if self.opts.get("previews"):
            os.makedirs(os.path.join(self.out, "previews"), exist_ok=True)
            pv = img.transpose(Image.FLIP_TOP_BOTTOM)
            pv.thumbnail((1024, 1024))
            pv.save(os.path.join(self.out, "previews", name + ".jpg"), quality=88)

    def detail_split(self, md, base_id, orig_uv, path):
        """the baked ground piece split by dominant H3VR layer; each part gets the bake plus that layer's detail map"""
        info = self.detail_info[base_id]
        layers = info["layers"]
        if self.opts.get("ground_mode", "layered") == "layered":
            return self.layered_split(md, base_id, orig_uv, info)
        if self.opts.get("ground_mode") == "tiled":
            return self.tiled_split(md, base_id, orig_uv, info)
        for L in layers:                       # fitted on the unsplit mesh (the split copies vertices)
            TR.tiles_per_meter_cached(L, md, orig_uv)
        order = TR.dominant_split(md, orig_uv, layers)
        out = []
        for (_, li) in order:
            k = (base_id, li)
            if k not in self.detail_mats:
                L = layers[li]
                tpm = TR.tiles_per_meter_cached(L, md, orig_uv)
                tpt = info["bake_tpm"] / (tpm * max(L["tiling"])) if tpm else 0
                tk = (L["key"], int(round(tpt)))
                if tk not in self.detail_tex:
                    img = TR.detail_texture(L["image"], tpt) if tpt else None
                    self.detail_tex[tk] = None if img is None else self.reg.add_generated(
                        "detail_%s_%d" % (L["tname"], tk[1]), img, T.DXT1, False)
                    w = L["image"].size[0]
                    self.detail_report.append(dict(layer=L["tname"], texture=w, tiling=list(L["tiling"]),
                                                   tile_m=round(1.0 / (tpm * max(L["tiling"])), 3) if tpm else None,
                                                   bake_texels_per_m=round(info["bake_tpm"], 1),
                                                   layer_texels_per_m=round(w * tpm * max(L["tiling"]), 1) if tpm else None,
                                                   detail=self.detail_tex[tk] is not None))
                tid = self.detail_tex[tk]
                if tid is None:
                    self.detail_mats[k] = base_id
                else:
                    e = dict(self.materials[base_id])
                    e.update(id=len(self.materials), name="%s_detail%d" % (e["name"], li), detail=tid,
                             detailSt=[1, 1, 0, 0], detailScale=2.0, detailUV1=True,
                             notes=(e.get("notes") or "") + "; detail map of %s" % L["tname"])
                    self.materials.append(e)
                    self.detail_mats[k] = e["id"]
            out.append(self.detail_mats[k])
        return out

    def layered_split(self, md, base_id, orig_uv, info):
        """revision 2.2: H3VR's layer 0 opaque everywhere, layers 3..1 as alpha-tested noise overlays whose coverage
        follows H3VR's vertex weights (see terrain.layered_ground)"""
        layers = info["layers"]
        for L in layers:
            TR.tiles_per_meter_cached(L, md, orig_uv)
        size = max(max(p[0] for p in md.pos) - min(p[0] for p in md.pos), max(p[2] for p in md.pos) - min(p[2] for p in md.pos))
        order = TR.layered_ground(md, orig_uv, layers, 0.35 if size < 80 else 2.0)
        out = []
        for (li, q) in order:
            k = (base_id, li, q)
            if k not in self.detail_mats:
                L = layers[li]
                e = dict(self.materials[base_id])
                nt = self.reg.add(L["mobj"], L["normal"], True) if L.get("normal") else -1
                if q is None:
                    bt = self.reg.add(L["mobj"], L["texenv"], False, "opaque_alpha")
                    e.update(template="PBR_N" if nt >= 0 else "PBR", color=[round(c, 4) for c in L["tint"]] + [1.0])
                    name = "%s_layer%d" % (e["name"], li)
                else:
                    tk = ("noise", L["key"])
                    if tk not in self.detail_tex:
                        rgb = L["image"].convert("RGB")
                        w = rgb.size[0]
                        a = TR.noise_alpha(w, max(8, w // 16), seed=zlib.crc32(L["key"].encode()))
                        rgba = rgb.copy()
                        rgba.putalpha(a)
                        self.detail_tex[tk] = self.reg.add_generated("ground_%s_mix" % L["tname"], rgba, T.DXT5, False)
                    bt = self.detail_tex[tk]
                    c = q / float(TR.LEVELS)
                    e.update(template="CUT_PBR_N", cutoff=0.5, queue=li,
                             color=[round(x, 4) for x in L["tint"]] + [round(TR.overlay_alpha(c), 4)])
                    name = "%s_layer%d_mix%d" % (e["name"], li, q)
                e.update(id=len(self.materials), name=name, base=bt, normal=nt, st=[1, 1, 0, 0], vertexTint=False, detail=-1,
                         kind="ground", notes="H3VR layer %s at full resolution%s" % (L["tname"], "" if q is None else ", coverage %d/%d" % (q, TR.LEVELS)))
                self.materials.append(e)
                self.detail_mats[k] = e["id"]
                if q is None or q == TR.LEVELS:
                    tpm = L.get("uv_per_m")
                    w = L["image"].size[0]
                    self.detail_report.append(dict(layer=L["tname"], material=name, texels_per_m=round(w * tpm * max(L["tiling"]), 1) if tpm else None,
                                                   normal=nt >= 0))
            out.append(self.detail_mats[k])
        self.log(f"  layered ground: {len(md.subs)} parts, {md.tris} triangles")
        return out

    def tiled_split(self, md, base_id, orig_uv, info):
        """revision 2.1: each part of the ground carries its dominant H3VR layer itself, at full resolution and with its
        normal map, on the layer's own tiled uv; vertex colors carry the blend's color relative to that layer (the
        detail-map variant of Footlong Standard ships only with custom-lightmap keywords, so a detail map is dropped)"""
        layers = info["layers"]
        for L in layers:
            TR.tiles_per_meter_cached(L, md, orig_uv)
        means = []
        for L in layers:
            if "mean" not in L:
                m = TR.mean_color(L["image"])
                L["mean"] = [m[i] * L["tint"][i] for i in range(3)]
            means.append(L["mean"])
        order = TR.dominant_split(md, orig_uv, layers, keep_colors=True)
        # dominant_split copied vertices in group order; colors were carried in md.col_out as the source weights
        out = []
        new_cols = []
        wsrc = md.col_out or []
        for k, w in enumerate(wsrc):
            li = md.layer_of[k]
            if w is None or len(layers) == 1:
                new_cols.append((1.0, 1.0, 1.0, 1.0))
                continue
            n = min(4, len(layers))
            tw = sum(w[c] for c in range(n)) or 1.0
            blend = [sum(w[c] * means[c][ch] for c in range(n)) / tw for ch in range(3)]
            base = means[li]
            new_cols.append(tuple(min(1.0, blend[ch] / max(base[ch], 1e-3)) for ch in range(3)) + (1.0,))
        md.col_out = new_cols
        md.uv0 = md.uv1_out
        md.uv1_out = None
        md.recalc_tan = True
        for (_, li) in order:
            k = (base_id, li, "tiled")
            if k not in self.detail_mats:
                L = layers[li]
                e = dict(self.materials[base_id])
                bt = self.reg.add(L["mobj"], L["texenv"], False, "opaque_alpha")
                nt = self.reg.add(L["mobj"], L["normal"], True) if L.get("normal") else -1
                e.update(id=len(self.materials), name="%s_layer%d" % (e["name"], li), base=bt, normal=nt, st=[1, 1, 0, 0],
                         template="PBR_N" if nt >= 0 else "PBR", color=[round(c, 4) for c in L["tint"]] + [1.0],
                         vertexTint=len(layers) > 1, detail=-1,
                         notes="H3VR layer %s tiled at full resolution%s" % (L["tname"], " with its normal map" if nt >= 0 else ""))
                self.materials.append(e)
                self.detail_mats[k] = e["id"]
                tpm = L.get("uv_per_m")
                w = L["image"].size[0]
                self.detail_report.append(dict(layer=L["tname"], piece_material=e["name"], texture=w, tiling=list(L["tiling"]),
                                               texels_per_m=round(w * tpm * max(L["tiling"]), 1) if tpm else None,
                                               bake_texels_per_m=round(info["bake_tpm"], 1), normal=nt >= 0))
            out.append(self.detail_mats[k])
        return out

    def walk_renderers(self, lv, mask):
        n_seen = 0
        for pid, o in lv.O.items():
            if o.type.name != "MeshRenderer":
                continue
            t = o.read_typetree()
            g = t["m_GameObject"]["m_PathID"]
            if not t["m_Enabled"] or not self.live(lv, g) or self.excluded(lv, g):
                continue
            mf = lv.component(g, "MeshFilter")
            if mf is None:
                continue
            mft = mf.read_typetree()
            mesh_obj = lv.res(mft["m_Mesh"])
            path = lv.path(g)
            if mesh_obj is None:
                ext = lv.ext_name(lv.sf, mft["m_Mesh"]["m_FileID"])
                if "default resources" in ext:
                    self.builtin_renderer(lv, g, t, mft, mask, path)
                continue
            n_seen += 1
            body = self.body_of(lv, g)
            sbi = t["m_StaticBatchInfo"]
            mats = [lv.res(m) for m in t["m_Materials"]]
            is_bake = False
            plain = path.startswith(PLAIN_GROUND)
            for mo in mats:
                if mo is not None and (lv.shader_name(mo).startswith("Alloy/Vertex Blend") or plain):
                    is_bake = True
            # 2.11 (cache format 8): the trees' vertex colors are kept, all four channels as H3VR has them. H3VR's
            # NatureManufacture tree shaders read red as the wind mask (0 at the foot, about 1 at the top); the others may
            # carry branch phase or flutter. Stored for a later version; 4.3's plugin does not put them on the meshes.
            wind = not is_bake and any(mo is not None and lv.shader_name(mo).startswith("NatureManufacture Shaders/") for mo in mats)
            wm = lv.world_of_go(g)
            if sbi["subMeshCount"] > 0:
                md = MS.extract(self.mcache, mesh_obj, sbi["firstSubMesh"], sbi["subMeshCount"], None,
                                want_colors=is_bake or wind, want_uv1=is_bake)
                space = "world"
            elif body is not None:
                rel = umath.mul(umath.inverse(lv.world_of_go(body)), wm)
                md = MS.extract(self.mcache, mesh_obj, matrix=rel, want_colors=wind)
                space = "body"
            else:
                md = MS.extract(self.mcache, mesh_obj, matrix=wm, want_colors=is_bake or wind, want_uv1=is_bake)
                space = "world"
            if md.vcount == 0:
                continue
            if not md.nrm:
                MS.fix_normals(md)
            orig_uv = {"uv0": list(md.uv0) if md.uv0 else None, "uv1": md.uv1} if is_bake else None
            mat_ids = []
            for i, mo in enumerate(mats[:max(1, len(md.subs))]):
                if mo is None:
                    mat_ids.append(-1)
                    continue
                mat_ids.append(self.material_for(lv, mo, bake_ctx=dict(md=md, name=path, plain=plain) if is_bake else None))
            baked = any(self.materials[m].get("kind") == "bake" for m in mat_ids if m >= 0)
            if is_bake and len(mat_ids) == 1 and mat_ids[0] in self.detail_info and not self.opts.get("no_detail"):
                mat_ids = self.detail_split(md, mat_ids[0], orig_uv, path)
            if wind and md.col and len(md.col) == md.vcount:
                # 2.11.1: UnityPy gives an uncompressed mesh's 8-bit colors as 0-255 (a compressed mesh's as 0-1), and
                # the cache stores 0-1 scaled to a byte. 2.11.0 stored 0-255 as is, so every nonzero mask became 255
                # and H3VR's graded mask (0 at the foot, rising to about 1 at the top) was lost
                top = max(max(c) for c in md.col)
                md.col_out = [tuple(v / 255.0 for v in c) for c in md.col] if top > 1.0 + 1e-6 else md.col
            mid = self.store_mesh(md, keep_tangents=not baked)
            if wind and md.col_out:
                self.mesh_index[mid]["wind"] = True       # the plugin leaves these colors off the mesh (see above)
            key = ("R", mid, tuple(mat_ids), space, path if space == "body" else "")
            rec = self.rend_by_key.get(key)
            if rec is None:
                rec = dict(id=len(self.renderers), name=lv.gos[g]["m_Name"], path=path, mesh=mid, mats=mat_ids,
                           layer=lv.gos[g]["m_Layer"], mask=0, tris=md.tris, space=space, body=None, lod=None,
                           static_batched=sbi["subMeshCount"] > 0)
                self.renderers.append(rec)
                self.rend_by_key[key] = rec
            rec["mask"] |= mask
            if space == "body":
                rec["body_path"] = lv.path(body)
            self._rend_of_obj[(lv.name, pid)] = rec["id"]
        return n_seen

    def builtin_renderer(self, lv, g, t, mft, mask, path):
        """renderers that use one of Unity's built-in meshes (Cube etc.): recorded by name for the plugin"""
        names = {10202: "Cube", 10206: "Cylinder", 10207: "Sphere", 10208: "Capsule", 10209: "Plane", 10210: "Quad"}
        pid = mft["m_Mesh"]["m_PathID"]
        prim = names.get(pid)
        if prim is None:
            self.warn(f"{path}: built-in mesh {pid} not known; skipped")
            return
        body = self.body_of(lv, g)
        wm = lv.world_of_go(g)
        if body is not None:
            wm = umath.mul(umath.inverse(lv.world_of_go(body)), wm)
        p, q, s = umath.decompose(wm)
        mats = []
        for m in t["m_Materials"]:
            mo = lv.res(m)
            mats.append(self.material_for(lv, mo) if mo is not None else -1)
        key = ("P", prim, tuple(mats), tuple(round(v, 4) for v in p), path)
        rec = self.rend_by_key.get(key)
        if rec is None:
            rec = dict(id=len(self.renderers), name=lv.gos[g]["m_Name"], path=path, mesh=-1, primitive=prim, mats=mats,
                       layer=lv.gos[g]["m_Layer"], mask=0, tris=12 if prim == "Cube" else 0,
                       space="body" if body is not None else "world", pos=r6(p), rot=r6(q), scale=r6(s), lod=None)
            if body is not None:
                rec["body_path"] = lv.path(body)
            self.renderers.append(rec)
            self.rend_by_key[key] = rec
        rec["mask"] |= mask

    def walk_lods(self, lv, mask):
        for pid, o in lv.O.items():
            if o.type.name != "LODGroup":
                continue
            t = o.read_typetree()
            g = t["m_GameObject"]["m_PathID"]
            if not t["m_Enabled"] or not self.live(lv, g) or self.excluded(lv, g):
                continue
            wm = lv.world_of_go(g)
            p, q, s = umath.decompose(wm)
            lods = []
            for li, L in enumerate(t["m_LODs"]):
                ids = []
                for r in L["renderers"]:
                    rid = self._rend_of_obj.get((lv.name, r["renderer"]["m_PathID"]))
                    if rid is not None:
                        ids.append(rid)
                lods.append(dict(h=round(L["screenRelativeHeight"], 6), renderers=ids))
            lp = t["m_LocalReferencePoint"]
            key = (lv.path(g), tuple(round(v, 3) for v in p))
            rec = self.lod_by_key.get(key)
            if rec is None:
                rec = dict(id=len(self.lodgroups), path=lv.path(g), pos=r6(p), rot=r6(q), scale=r6(s),
                           ref=r6((lp["x"], lp["y"], lp["z"])), size=round(t["m_Size"], 5), fade=t["m_FadeMode"],
                           lods=lods, mask=0)
                self.lodgroups.append(rec)
                self.lod_by_key[key] = rec
            else:
                for a, b in zip(rec["lods"], lods):
                    for rid in b["renderers"]:
                        if rid not in a["renderers"]:
                            a["renderers"].append(rid)
            rec["mask"] |= mask
            for li, L in enumerate(rec["lods"]):
                for rid in L["renderers"]:
                    self.renderers[rid]["lod"] = [rec["id"], li]

    def walk_colliders(self, lv, mask):
        for pid, o in lv.O.items():
            tn = o.type.name
            if tn not in ("BoxCollider", "SphereCollider", "CapsuleCollider", "MeshCollider"):
                continue
            t = o.read_typetree()
            g = t["m_GameObject"]["m_PathID"]
            if not t["m_Enabled"] or not self.live(lv, g) or self.excluded(lv, g):
                continue
            if t.get("m_IsTrigger"):
                continue
            path = lv.path(g)
            body = self.body_of(lv, g)
            wm = lv.world_of_go(g)
            if body is not None:
                rel = umath.mul(umath.inverse(lv.world_of_go(body)), wm)
                body_path = lv.path(body)
            else:
                rel = wm
                body_path = None
            self.add_collider(lv, tn, t, g, path, rel, body_path, mask)

    def add_collider(self, lv, tn, t, g, path, rel, body_path, mask, force_convex=False, surface_hint=None):
        """one collider record; rel = the collider's matrix in its body's space (or world)"""
        if True:
            pm = None
            for a in lv.ancestors(g):
                pm = lv.pmat(a)
                if pm is not None:
                    break
            surf = surface_name(pm)
            how = "pmat" if surf else "guess"
            if not surf:
                surf = guess_surface(surface_hint or path)
            rec = dict(surface_from=how,type=tn.replace("Collider", "").lower(), path=path, layer=lv.gos[g]["m_Layer"],
                       pmat=list(pm) if pm else None, surface=surf, mask=0)
            body = body_path
            if body_path is not None:
                rec["body_path"] = body_path
            if tn == "MeshCollider":
                mo = lv.res(t["m_Mesh"])
                if mo is None:
                    self.warn(f"{path}: mesh collider without a readable mesh; skipped")
                    return
                convex = bool(t["m_Convex"])
                convex = convex or force_convex
                if body is None and not convex:
                    md = MS.extract(self.mcache, mo, matrix=rel)
                    rec.update(mesh=self.store_mesh(md, collision=True), convex=False, pos=[0, 0, 0], rot=[0, 0, 0, 1], scale=[1, 1, 1])
                else:
                    p, q, s = umath.decompose(rel)
                    md = MS.extract(self.mcache, mo)
                    rec.update(mesh=self.store_mesh(md, collision=True), convex=convex, pos=r6(p), rot=r6(q), scale=r6(s))
            else:
                p, q, s = umath.decompose(rel)
                if umath.max_skew(rel) > 0.01:
                    self.warn(f"{path}: sheared transform for a {tn}; approximated")
                rec.update(pos=r6(p), rot=r6(q), scale=r6(s))
                c = t["m_Center"]
                rec["center"] = r6((c["x"], c["y"], c["z"]))
                if tn == "BoxCollider":
                    sz = t["m_Size"]
                    rec["size"] = r6((sz["x"], sz["y"], sz["z"]))
                elif tn == "SphereCollider":
                    rec["radius"] = round(t["m_Radius"], 6)
                else:
                    rec["radius"] = round(t["m_Radius"], 6)
                    rec["height"] = round(t["m_Height"], 6)
                    rec["direction"] = t["m_Direction"]
            key = json.dumps({k: v for k, v in rec.items() if k != "mask"}, sort_keys=True)
            ex = self.coll_by_key.get(key)
            if ex is None:
                rec["id"] = len(self.colliders)
                self.colliders.append(rec)
                self.coll_by_key[key] = rec
                ex = rec
            ex["mask"] |= mask

    def walk_bodies(self, lv, mask):
        for pid, o in lv.O.items():
            if o.type.name != "Rigidbody":
                continue
            t = o.read_typetree()
            g = t["m_GameObject"]["m_PathID"]
            if not self.live(lv, g) or self.excluded(lv, g) or t["m_IsKinematic"]:
                continue
            path = lv.path(g)
            p, q, s = umath.decompose(lv.world_of_go(g))
            rec = self.body_by_path.get(path)
            if rec is None:
                rec = dict(id=len(self.bodies), path=path, name=lv.gos[g]["m_Name"], pos=r6(p), rot=r6(q), scale=r6(s),
                           mass=round(t["m_Mass"], 5), drag=round(t["m_Drag"], 5), angularDrag=round(t["m_AngularDrag"], 5),
                           gravity=bool(t["m_UseGravity"]), interpolate=t["m_Interpolate"], constraints=t["m_Constraints"],
                           collision=t["m_CollisionDetection"], layer=lv.gos[g]["m_Layer"], joints=[], mask=0)
                for c in lv.components(g):
                    if c.type.name not in ("CharacterJoint", "HingeJoint", "FixedJoint", "ConfigurableJoint", "SpringJoint"):
                        continue
                    jt = c.read_typetree()
                    rec["joints"].append(self.joint(lv, g, c.type.name, jt))
                self.bodies.append(rec)
                self.body_by_path[path] = rec
            rec["mask"] |= mask

    def joint(self, lv, g, kind, jt):
        cb = lv.res(jt["m_ConnectedBody"])
        j = dict(type=kind, anchor=r6([jt["m_Anchor"][k] for k in "xyz"]), axis=r6([jt["m_Axis"][k] for k in "xyz"]),
                 autoConnected=bool(jt.get("m_AutoConfigureConnectedAnchor", True)),
                 connectedAnchor=r6([jt["m_ConnectedAnchor"][k] for k in "xyz"]),
                 enableCollision=bool(jt.get("m_EnableCollision", False)), breakForce=jt.get("m_BreakForce", float("inf")),
                 breakTorque=jt.get("m_BreakTorque", float("inf")), preprocessing=bool(jt.get("m_EnablePreprocessing", True)),
                 massScale=jt.get("m_MassScale", 1.0), connectedMassScale=jt.get("m_ConnectedMassScale", 1.0))
        if math.isinf(j["breakForce"]):
            j["breakForce"] = -1
        if math.isinf(j["breakTorque"]):
            j["breakTorque"] = -1
        if kind == "CharacterJoint":
            for k in ("m_SwingAxis",):
                j["swingAxis"] = r6([jt[k][c] for c in "xyz"])
            for k in ("m_LowTwistLimit", "m_HighTwistLimit", "m_Swing1Limit", "m_Swing2Limit"):
                v = jt[k]
                j[k[2:]] = dict(limit=v["limit"], bounciness=v["bounciness"], contactDistance=v["contactDistance"])
            for k in ("m_TwistLimitSpring", "m_SwingLimitSpring"):
                v = jt[k]
                j[k[2:]] = dict(spring=v["spring"], damper=v["damper"])
            j["projection"] = dict(enabled=bool(jt.get("m_EnableProjection", False)), distance=jt.get("m_ProjectionDistance", 0.1),
                                   angle=jt.get("m_ProjectionAngle", 180))
        if cb is not None:
            ct = cb.read_typetree()
            cg = ct["m_GameObject"]["m_PathID"]
            cpath = lv.path(cg)
            if not ct["m_IsKinematic"] and self.live(lv, cg):
                j["connected"] = cpath
            else:
                # kinematic or inactive: becomes part of the static world; anchor in world space
                j["connected"] = None
                cw = lv.world_of_go(cg)
                if j["autoConnected"]:
                    j["connectedWorld"] = r6(umath.point(lv.world_of_go(g), j["anchor"]))
                else:
                    j["connectedWorld"] = r6(umath.point(cw, j["connectedAnchor"]))
                j["connectedStaticPath"] = cpath
        else:
            j["connected"] = None
            j["connectedWorld"] = r6(umath.point(lv.world_of_go(g), j["anchor"])) if j["autoConnected"] else j["connectedAnchor"]
        return j

    # ----------------------------------------------------------------------------------------- environment
    def environment(self, lv, variant):
        envd, skyd, refl = E.describe(lv)
        out = dict(envd)
        # skybox
        if skyd is not None:
            sk = dict(material=skyd["material"], source_shader=skyd["shader"], rotation=skyd["rotation"],
                      exposure=skyd["exposure"], tint=skyd["tint"])
            if skyd["shader"] == "Skybox/6 Sided":
                fname = "sky_%s.f45c" % variant
                views = {}
                for face, prop in E.SIX.items():
                    to = skyd["_tex"].get(prop)
                    views[face] = T.level0_image(to.read()).transpose(Image.FLIP_TOP_BOTTOM).convert("RGB")
                faces, rep = E.sky_faces_from_six(views)
                self.report["sky_%s_orientation" % variant] = rep
                size = max(f.size[0] for f in faces.values())
                chains = []
                mips = None
                for f in E.FACE_ORDER:
                    data, mips = T.build_chain(faces[f].resize((size, size)), T.DXT1)
                    chains.append(data)
                self.write_bytes(fname, T.pack_f45c(T.DXT1, size, mips, chains, False))
                sk.update(file=fname, format="DXT1", size=size, mips=mips, from_six=True)
                self.sky_preview(variant, faces)
                if refl is not None and refl.type.name == "Cubemap":
                    cf, csz, cm, cchains = T.cubemap_faces(refl.read())
                    if cf == T.BC6H:
                        cap = {}
                        for i, f in enumerate(E.FACE_ORDER):
                            cap[f] = E.normalize_brightness(T.bc6h_preview(cchains[i][:T.level_size(cf, csz, csz)], csz).convert("RGB").resize((128, 128)))
                        ours = {f: E.normalize_brightness(img.resize((128, 128))) for f, img in faces.items()}
                        cmpres = E.compare_with_capture(ours, skyd["rotation"], cap)
                        self.report["sky_%s_vs_capture" % variant] = cmpres
                        self.log(f"  sky check against H3VR's reflection capture: {cmpres} (lower is closer)")
            elif skyd["shader"] == "Skybox/Cubemap":
                cube = skyd["_tex"].get("_Tex")
                fname = "sky_%s.f45c" % variant
                fmt, size, mips, chains = T.cubemap_faces(cube.read())
                drop = 0
                maxsize = self.opts.get("sky_max") or 4096
                while (size >> drop) > maxsize and mips - drop > 1:
                    drop += 1
                if drop:
                    chains = [c[T.chain_size(fmt, size, size, drop):] for c in chains]
                    size >>= drop
                    mips -= drop
                self.write_bytes(fname, T.pack_f45c(fmt, size, mips, chains, False))
                sk.update(file=fname, format=T.NAMES.get(fmt, str(fmt)), size=size, mips=mips, from_six=False)
                prev = {}
                for i, f in enumerate(E.FACE_ORDER):
                    if fmt == T.BC6H:
                        lvl = min(mips - 1, max(0, int(math.log2(max(1, size // 256)))))
                        off = T.chain_size(fmt, size, size, lvl)
                        s = max(1, size >> lvl)
                        prev[f] = T.bc6h_preview(chains[i][off:off + T.level_size(fmt, s, s)], s).convert("RGB")
                self.sky_preview(variant, prev)
            else:
                self.warn(f"{variant}: skybox shader {skyd['shader']} not handled; the plugin will keep a plain sky")
            out["skybox"] = sk
        if refl is not None and refl.type.name == "Cubemap":
            fmt, size, mips, chains = T.cubemap_faces(refl.read())
            fname = "refl_%s.f45c" % variant
            self.write_bytes(fname, T.pack_f45c(fmt, size, mips, chains, False))
            out["reflection"]["file"] = fname
            out["reflection"]["format"] = T.NAMES.get(fmt, str(fmt))
            out["reflection"]["size"] = size
            out["reflection"]["mips"] = mips
            out["reflection"]["name"] = refl.read().m_Name
        return out

    def sky_preview(self, variant, faces):
        if not self.opts.get("previews") or not faces:
            return
        os.makedirs(os.path.join(self.out, "previews"), exist_ok=True)
        s = 256
        strip = Image.new("RGB", (s * 6, s))
        for i, f in enumerate(E.FACE_ORDER):
            if f in faces:
                strip.paste(faces[f].resize((s, s)), (i * s, 0))
        strip.save(os.path.join(self.out, "previews", "sky_%s_faces.jpg" % variant), quality=88)

    # ----------------------------------------------------------------------------------------- misc content
    def points(self, lv):
        pts = {}
        for name, key in (("[ResetPoint]", "spawn"), ("ItemSpawnerPanelV2", "kiosk")):
            found = lv.find(name)
            if not found:
                self.warn(f"{lv.name}: no {name}")
                continue
            g = found[0]
            m = lv.world_of_go(g)
            p, q, s = umath.decompose(m)
            fwd = umath.normalize(umath.vector(m, (0, 0, 1)))
            pts[key] = dict(pos=r6(p), rot=r6(q), forward=r6(fwd), yaw=round(umath.yaw_degrees(fwd), 3), path=lv.path(g))
        # the kiosk's footprint (its renderers' world bounds) so the Vendo can stand where it stood
        ks = lv.find("ItemSpawnerPanelV2")
        if ks:
            mn, mx = [1e9] * 3, [-1e9] * 3
            stack = [ks[0]]
            while stack:
                g = stack.pop()
                stack += lv.children(g)
                if not self.live(lv, g):
                    continue
                mf = lv.component(g, "MeshFilter")
                mr = lv.component(g, "MeshRenderer")
                if mf is None or mr is None:
                    continue
                mo = lv.res(mf.read_typetree()["m_Mesh"])
                if mo is None:
                    continue
                md = MS.extract(self.mcache, mo, matrix=lv.world_of_go(g))
                b = MS.bounds(md.pos)
                for k in range(3):
                    mn[k] = min(mn[k], b[k])
                    mx[k] = max(mx[k], b[k + 3])
            if mn[0] < 1e8:
                pts["kiosk"]["bounds"] = r6(mn + mx)
        # target positions for the self-test (the hanging steel plates)
        tg = []
        for b in self.bodies:
            if "SteelPlate" in b["name"]:
                tg.append(dict(name=b["name"], pos=b["pos"]))
        pts["targets"] = tg
        return pts

    def thumbnails(self, files):
        """H3VR's main-menu scene definitions (sharedassets0) for the two scenes: name, description, sprite"""
        sa0 = files.get("sharedassets0.assets")
        found = {}
        if sa0 is None:
            self.warn("sharedassets0.assets not loaded: no thumbnails")
            return found
        wanted = {"Friendly45_New": "day", "Friendly45_Dark": "night"}
        for pid, o in sa0.objects.items():
            if o.type.name != "MonoBehaviour":
                continue
            raw = o.get_raw_data()
            if b"Friendly45_" not in raw:
                continue
            fields = S.Level.mb_fields(o)
            strs, ptrs = [], []
            p = 0
            while p + 4 <= len(fields):
                n = struct.unpack_from("<i", fields, p)[0]
                if 0 < n < 4096 and p + 4 + n <= len(fields):
                    s = fields[p + 4:p + 4 + n]
                    try:
                        txt = s.decode("utf-8")
                        if all(c.isprintable() or c in "\r\n" for c in txt):
                            strs.append(txt)
                            p = (p + 4 + n + 3) & ~3
                            continue
                    except UnicodeDecodeError:
                        pass
                if n == 0 and p + 12 <= len(fields):
                    fid, ppid = struct.unpack_from("<iq", fields, p)
                    if ppid:
                        ptrs.append((fid, ppid))
                        p += 12
                        continue
                    strs.append("")
                    p += 4
                    continue
                p += 4
            scene_name = next((s for s in strs if s in wanted), None)
            if scene_name is None:
                continue
            variant = wanted[scene_name]
            texts = [s for s in strs if s and s != scene_name]
            sprite = None
            for fid, ppid in ptrs:
                so = (sa0.objects.get(ppid) if fid == 0 else None)
                if so is not None and so.type.name == "Sprite":
                    sprite = so.read()
            entry = dict(def_name=S.Level.mb_name(o), name=texts[0] if texts else scene_name,
                         kind=texts[1] if len(texts) > 1 else "", description=texts[2] if len(texts) > 2 else "")
            if sprite is not None:
                tex = sprite.m_RD.texture.read()
                img = T.level0_image(tex).transpose(Image.FLIP_TOP_BOTTOM)
                rc = sprite.m_Rect
                H = tex.m_Height
                box = (int(rc.x), int(H - rc.y - rc.height), int(rc.x + rc.width), int(H - rc.y))
                img = img.crop(box).convert("RGB")
                fname = "thumb_%s.png" % variant
                img.save(os.path.join(self.out, fname), optimize=True)
                entry.update(thumbnail=fname, width=img.size[0], height=img.size[1], sprite=sprite.m_Name, texture=tex.m_Name)
            found[variant] = entry
            self.log(f"  {variant}: '{entry['name']}' thumbnail {entry.get('width')}x{entry.get('height')} from {entry['def_name']}")
        return found

    def ambience(self, lv):
        for pid, o in lv.O.items():
            if o.type.name != "AudioSource":
                continue
            t = o.read_typetree()
            g = t["m_GameObject"]["m_PathID"]
            if not self.live(lv, g) or lv.gos[g]["m_Name"] != "_AmbientAudio":
                continue
            clip = lv.res(t["m_audioClip"])
            if clip is None:
                return None
            c = clip.read()
            try:
                from . import fmodpcm
                r = c.m_Resource
                raw = T.read_stream(r.m_Source, r.m_Offset, r.m_Size, c.object_reader.assets_file) if r and r.m_Source else bytes(c.m_AudioData)
                if raw[:4] == b"RIFF":
                    wav = raw
                else:
                    wav, ch, rate, sec = fmodpcm.fsb_to_wav(raw)
            except Exception as ex:
                self.warn(f"ambience clip {c.m_Name}: cannot decode ({ex}); the plugin will use the game's own ambience")
                return None
            fname = "ambience.wav"
            self.write_bytes(fname, bytes(wav))
            return dict(file=fname, clip=c.m_Name, volume=t["m_Volume"], loop=bool(t["Loop"]), bytes=len(wav),
                        frequency=getattr(c, "m_Frequency", 0), channels=getattr(c, "m_Channels", 0),
                        length=round(getattr(c, "m_Length", 0.0), 3))
        return None

    # ----------------------------------------------------------------------------------------- output
    def write_bytes(self, name, data):
        p = os.path.join(self.out, name)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p + ".tmp", "wb") as f:
            f.write(data)
        os.replace(p + ".tmp", p)
        self.written[name] = len(data)

    def prune_textures(self):
        """drop textures no material uses any more (e.g. the outer ring's grass once it is baked) and renumber"""
        # particle billboards (breakables.py) and the clay thrower's panel sprites (flinger.py): {"texture": id}
        fx_users = list(getattr(self, "fx_tex_users", [])) + list(self.ui_tex_users)
        used = sorted({m.get(k, -1) for m in self.materials for k in ("base", "normal", "pbr", "detail", "emissionMap") if m.get(k, -1) >= 0}
                      | {u["texture"] for u in fx_users if u.get("texture", -1) >= 0})
        remap = {old: new for new, old in enumerate(used)}
        dropped = [e["name"] for e in self.reg.order if e["id"] not in remap]
        self.reg.order = [e for e in self.reg.order if e["id"] in remap]
        for e in self.reg.order:
            e["id"] = remap[e["id"]]
        for m in self.materials:
            for k in ("base", "normal", "pbr", "detail", "emissionMap"):
                if m.get(k, -1) >= 0:
                    m[k] = remap[m[k]]
        for u in fx_users:
            if u.get("texture", -1) >= 0:
                u["texture"] = remap[u["texture"]]
        if dropped:
            self.log(f"  {len(dropped)} texture(s) no material uses: not written ({', '.join(dropped)})")

    def write_textures(self):
        out = []
        n = len(self.reg.order)
        for i, e in enumerate(self.reg.order):
            fname = "tex/%03d.f45t" % e["id"]
            self.trace(f"texture {e['id']} {e['name']} ({e['src']}, {e['convert'] or 'as is'})")
            if e.get("obj") is None:
                data, mips = T.build_chain(e["image"], e["fmt"])
                w, h = e["image"].size
                fmt = e["fmt"]
            elif e["convert"] == "opaque_alpha":
                fmt, w, h, mips, data = T.convert_texture2d(e["obj"].read())
                if fmt == T.DXT5:
                    data = T.dxt5_opaque(data)
            elif e["convert"]:
                img = T.level0_image(e["obj"].read())
                orm = M.convert_packed(img, e["convert"]).convert("RGBA")
                data, mips = T.build_chain(orm, T.DXT1)
                w, h = orm.size
                fmt = T.DXT1
            else:
                fmt, w, h, mips, data = T.convert_texture2d(e["obj"].read())
            self.write_bytes(fname, T.pack_f45t(fmt, w, h, mips, data, e["linear"]))
            out.append(dict(id=e["id"], file=fname, name=e["name"], src=e["src"], width=w, height=h, format=T.NAMES.get(fmt, str(fmt)),
                            unity_format=fmt, mips=mips, linear=e["linear"], convert=e["convert"], bytes=len(data)))
            if (i + 1) % 20 == 0 or i + 1 == n:
                self.log(f"  textures {i + 1}/{n}")
        return out

    def flush_meshes(self):
        p = os.path.join(self.out, "meshes.bin")
        with open(p + ".tmp", "wb") as f:
            for pad, blob in self.mesh_blobs:
                f.write(b"\0" * pad)
                f.write(blob)
        os.replace(p + ".tmp", p)
        self.written["meshes.bin"] = os.path.getsize(p)

    # ----------------------------------------------------------------------------------------- main
    def run(self):
        t0 = time.time()
        self.written = {}
        info = SRC.identify(self.install, self.log, self.opts.get("say"), self.opts.get("warn"))
        self.report["source"] = {k: v for k, v in info.items() if k != "files"}
        self.report["source"]["files"] = {k: {"size": v[0], "sha1": v[1]} for k, v in info["files"].items()}
        self.log("loading the scenes (UnityPy)")
        env, files = SRC.open_env(self.install, info)
        T.DATA_DIR = os.path.join(self.install, "h3vr_Data")
        day = S.Level(files, info["day_level"])
        night = S.Level(files, info["night_level"])
        self.reg = M.TexRegistry(day)
        self._rend_of_obj = {}
        for lv, mask, nm in ((day, DAY, "day"), (night, NIGHT, "night")):
            self.log(f"{nm}: {lv.name}: {len(lv.gos)} game objects")
            self.walk_bodies(lv, mask)
            n = self.walk_renderers(lv, mask)
            self.walk_lods(lv, mask)
            self.walk_colliders(lv, mask)
            self.log(f"  {n} mesh renderers walked; totals so far: {len(self.renderers)} renderers, {len(self.mesh_index)} meshes, "
                     f"{len(self.materials)} materials, {len(self.colliders)} colliders, {len(self.bodies)} bodies")
        self.log("vault props (H3VR's default vault scenes)")
        from . import props as P
        if self.opts.get("no_props"):
            self.props, self.items, skipped = [], [], {}
        else:
            self.props, self.items, skipped = P.extract_props(self, self.install, self.log)
        for k, v in skipped.items():
            self.warn(f"vault prop {k}: {v}")
        if hasattr(self, "breakables"):
            from . import breakables as BR
            P.scene_steel(self, [day, night], self.log)
            self.breakables["pools"] = BR.audio_pools(files)
            try:
                self.breakables["blast"] = BR.frag_blast(self.install, self.log)
            except Exception as e:
                self.warn(f"H3VR's frag explosion could not be read ({e}); grenades act on the props through their fragments only")
            self.log(f"  H3VR's pooled audio sources: {', '.join(sorted(self.breakables['pools']))}")
        for i, b in enumerate(self.bodies):
            b["id"] = i
        # 2.11 (plugin 4.3): H3VR's flashlight attachments for the Vendo, in their own files under lights/
        self.lights = None
        if not self.opts.get("no_lights"):
            self.log("flashlights (H3VR's attachments)")
            from . import lights as LT
            try:
                self.lights = LT.extract(self, self.install, files, self.log)
            except Exception as e:
                self.warn(f"the flashlights could not be converted ({e.__class__.__name__}: {e}); the Vendo has none")
            self.report["lights"] = self.lights
        self.log("environment")
        envs = {"day": self.environment(day, "day"), "night": self.environment(night, "night")}
        pts = self.points(day)
        self.log("thumbnails and texts")
        levels = self.thumbnails(files)
        self.log("ambience")
        amb = self.ambience(day)
        self.log("textures")
        self.prune_textures()
        textures = self.write_textures()
        self.flush_meshes()
        scene = dict(format=FORMAT_VERSION, extractor=EXTRACTOR_VERSION, levels=levels, environment=envs, points=pts,
                     ambience=amb, textures=textures, materials=self.materials, meshes=self.mesh_index,
                     renderers=self.renderers, lodgroups=self.lodgroups, colliders=self.colliders, bodies=self.bodies,
                     props=self.props, items=self.items, breakables=getattr(self, "breakables", None),
                     lights=getattr(self, "lights", None))
        stats = self.stats(scene)
        scene["stats"] = stats
        data = json.dumps(scene, indent=1, sort_keys=False).encode("utf-8")
        self.write_bytes("scene.json", data)
        self.report["stats"] = stats
        self.report["ground_detail"] = self.detail_report
        self.report["seconds"] = round(time.time() - t0, 1)
        return scene

    def stats(self, scene):
        st = {}
        for variant, bit in (("day", DAY), ("night", NIGHT)):
            rs = [r for r in scene["renderers"] if r["mask"] & bit]
            lod0 = [r for r in rs if not r.get("lod") or r["lod"][1] == 0]
            cs = [c for c in scene["colliders"] if c["mask"] & bit]
            ctype = {}
            for c in cs:
                ctype[c["type"]] = ctype.get(c["type"], 0) + 1
            st[variant] = dict(renderers=len(rs), triangles_all_lods=sum(r["tris"] for r in rs),
                               triangles_lod0=sum(r["tris"] for r in lod0), colliders=len(cs), collider_types=ctype,
                               colliders_without_surface=sum(1 for c in cs if not c.get("surface")),
                               colliders_surface_guessed=sum(1 for c in cs if c.get("surface_from") == "guess"),
                               lodgroups=sum(1 for g in scene["lodgroups"] if g["mask"] & bit),
                               bodies=sum(1 for b in scene["bodies"] if b["mask"] & bit))
        st["meshes"] = len(scene["meshes"])
        st["mesh_vertices"] = sum(m["v"] for m in scene["meshes"])
        st["materials"] = len(scene["materials"])
        st["materials_fallback"] = sum(1 for m in scene["materials"] if m.get("fallback"))
        st["materials_by_template"] = {}
        for m in scene["materials"]:
            st["materials_by_template"][m["template"]] = st["materials_by_template"].get(m["template"], 0) + 1
        st["textures"] = len(scene["textures"])
        st["texture_bytes"] = sum(t["bytes"] for t in scene["textures"])
        return st

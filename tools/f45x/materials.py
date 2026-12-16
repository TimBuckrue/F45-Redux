"""Map H3VR's materials (Alloy, NatureManufacture, Unity Standard) onto H3VR2's "Shader Graphs/Footlong Standard".

Footlong Standard keyword sets that exist in H3VR2's content (so their shader variants are in the game), from a scan
of every material in the converted container (notes/analysis/h2_fs_keywords.py):
  PBR        _BASEALPHAMODE_PBRMAP
  PBR_N      _BASEALPHAMODE_PBRMAP _NORMALMAP
  PBR_EMIT   _BASEALPHAMODE_PBRMAP _EMISSION
  PBR_N_EMIT _BASEALPHAMODE_PBRMAP _EMISSION _NORMALMAP
  CUT_PBR_N  _ALPHATEST_ON _BASEALPHAMODE_PBRMAP _NORMALMAP
  CUT_ROUGH  _ALPHATEST_ON _BASEALPHAMODE_ALPHAROUGH
_PbrMap channels: R occlusion, G roughness, B metal (H3VR2's own maps are named *_ORM); _OccRoughMetal multiplies them,
and a material without a _PbrMap samples the default white texture, so _OccRoughMetal then gives the values.
Normal maps: H3VR's DXT5 normal maps (y in RGB, x in alpha) have the layout H3VR2's own use, so they are kept as-is.
"""
from PIL import Image, ImageChops, ImageOps

from . import textures as T


def _props(mt):
    sp = mt["m_SavedProperties"]
    tex = {k: v for k, v in sp["m_TexEnvs"]}
    fl = {k: v for k, v in sp["m_Floats"]}
    col = {k: v for k, v in sp["m_Colors"]}
    return tex, fl, col


def _rgba(c, default=(1, 1, 1, 1)):
    if not c:
        return list(default)
    return [round(c["r"], 5), round(c["g"], 5), round(c["b"], 5), round(c["a"], 5)]


class TexRegistry:
    """textures the materials use; converted and written by the writer. key -> entry dict"""

    def __init__(self, level):
        self.level = level
        self.entries = {}       # key -> dict(id, kind, obj, linear, convert)
        self.order = []

    def add(self, mat_obj, texenv, linear, convert=None):
        o = self.level.res(texenv["m_Texture"], mat_obj.assets_file) if texenv else None
        if o is None or o.type.name != "Texture2D":
            return -1
        k = (self.level.key(o), linear, convert)
        if k not in self.entries:
            e = dict(id=len(self.order), obj=o, linear=linear, convert=convert, name=o.read().m_Name,
                     src="%s:%d" % self.level.key(o))
            self.entries[k] = e
            self.order.append(e)
        return self.entries[k]["id"]

    def add_object(self, o, linear, convert=None):
        """a Texture2D object itself (the clay thrower's panel sprites); its id"""
        if o is None or o.type.name != "Texture2D":
            return -1
        k = (self.level.key(o), linear, convert)
        if k not in self.entries:
            e = dict(id=len(self.order), obj=o, linear=linear, convert=convert, name=o.read().m_Name,
                     src="%s:%d" % self.level.key(o))
            self.entries[k] = e
            self.order.append(e)
        return self.entries[k]["id"]

    def add_generated(self, name, image, fmt, linear):
        e = dict(id=len(self.order), obj=None, linear=linear, convert=None, name=name, src="generated",
                 image=image, fmt=fmt)
        self.order.append(e)
        return e["id"]


def _st(texenv):
    if not texenv:
        return [1, 1, 0, 0]
    s, o = texenv["m_Scale"], texenv["m_Offset"]
    return [round(s["x"], 6), round(s["y"], 6), round(o["x"], 6), round(o["y"], 6)]


def _small(level, mat_obj, texenv):
    o = level.res(texenv["m_Texture"], mat_obj.assets_file) if texenv else None
    if o is None:
        return None
    img = T.level0_image(o.read())
    img.thumbnail((64, 64))
    return img


def _albedo_luminance(level, mat_obj, texenv, color):
    """mean sRGB luminance of base texture x color (1 x color when there is no texture)"""
    from PIL import ImageStat
    img = _small(level, mat_obj, texenv)
    m = [1.0, 1.0, 1.0] if img is None else [v / 255.0 for v in ImageStat.Stat(img.convert("RGB")).mean]
    c = [m[i] * color[i] for i in range(3)]
    return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]


def _channel_mean(level, mat_obj, texenv, ch):
    from PIL import ImageStat
    img = _small(level, mat_obj, texenv)
    return 0.0 if img is None else ImageStat.Stat(img.convert("RGBA")).mean[ch] / 255.0


def classify(level, mat_obj, reg, bake_hook=None):
    """material entry (dict) for the cache; bake_hook(mat entry) is called for blend (terrain) shaders"""
    mt = level.tt(mat_obj)
    shader = level.shader_name(mat_obj)
    kw = set((mt.get("m_ShaderKeywords") or "").split())
    tags = dict(mt.get("stringTagMap") or [])
    tex, fl, col = _props(mt)
    e = dict(name=mt["m_Name"], shader=shader, template="PBR", base=-1, st=[1, 1, 0, 0], color=[1, 1, 1, 1],
             normal=-1, bump=1.0, pbr=-1, orm=[1.0, 0.9, 0.0], cutoff=0.5, cull=2, emission=[0, 0, 0],
             emissionIntensity=0.0, fallback=False, notes="",
             # 3.7 (extractor 2.9.0): H3VR drew it without specular highlights and glossy reflections (its terrain, its
             # weighted-blend grass, some bark): the plugin turns Footlong Standard's matching keywords on
             specOff="_SPECULARHIGHLIGHTS_OFF" in kw and "_GLOSSYREFLECTIONS_OFF" in kw)
    cutout = ("_ALPHATEST_ON" in kw or tags.get("RenderType") == "TransparentCutout"
              or mt.get("m_CustomRenderQueue", -1) == 2450)

    def base_from(name):
        t = tex.get(name)
        e["base"] = reg.add(mat_obj, t, False)
        e["st"] = _st(t)

    def normal_from(name, scale_key="_BumpScale"):
        t = tex.get(name)
        if t is None:
            return
        scale = fl.get(scale_key, 1.0)
        if scale <= 0:
            return
        e["normal"] = reg.add(mat_obj, t, True)
        e["bump"] = round(scale, 4)

    if shader.startswith("Alloy/Vertex Blend") or shader.startswith("Alloy/Weighted Blend"):
        e["template"] = "PBR"
        e["orm"] = [1.0, 0.92, 0.0]
        e["kind"] = "bake"
        if bake_hook:
            bake_hook(e, mat_obj, mt, tex, fl, col)
        return e

    if shader.startswith("Alloy/"):
        base_from("_MainTex")
        e["color"] = _rgba(col.get("_Color"))
        normal_from("_BumpMap")
        spec = tex.get("_SpecTex")
        rough = fl.get("_Roughness", 0.7)
        metal = fl.get("_Metal", fl.get("_Metallic", 0.0))
        if spec and level.res(spec["m_Texture"], mat_obj.assets_file) is not None:
            e["pbr"] = reg.add(mat_obj, spec, True, "alloy_spec")
            e["orm"] = [1.0, 1.0, 1.0]
            # Metal in Footlong Standard (URP) takes its whole color from reflections tinted by the albedo. H3VR2's own
            # steel (the targets' Metal_TrimsheetMaster_Bare) has albedo 0.47 and metal 0.69; H3VR's Alloy iron has
            # albedo 0.26 x 0.54 = 0.14 and metal 1.0, which in URP is black (first runs: black plates). Such dark
            # metals become painted steel: metal off, H3VR's albedo and roughness kept. (Any mostly-metal map gets the same, since
            # the level's reflections do not reach the shader; see notes/DESIGN.md, revision 1.2.)
            lum = _albedo_luminance(level, mat_obj, tex.get("_MainTex"), e["color"])
            sp_mean = _channel_mean(level, mat_obj, spec, 0)
            if sp_mean > 0.5:
                e["orm"] = [1.0, 1.0, 0.0]
                e["notes"] = "metal (albedo %.2f, metal %.2f): metal off so it is not black in URP" % (lum, sp_mean)
        else:
            # roughness kept below 1: H3VR's clay-thrower pad (Alloy, _Roughness 1, no packed map) rendered its top black
            e["orm"] = [1.0, round(min(0.95, max(0.05, rough)), 4), round(min(1.0, max(0.0, metal)), 4)]
        ao = tex.get("_Ao2Map")
        if "_AO2_ON" in kw and ao is not None:
            # Alloy's second ambient-occlusion map is on UV1 (a layout Footlong Standard cannot sample next to a tiled
            # base map): its mean darkens the base color instead (H3VR: the clay-thrower's concrete pad)
            ao_obj = level.res(ao["m_Texture"], mat_obj.assets_file)
            if ao_obj is not None:
                from PIL import ImageStat
                img = T.level0_image(ao_obj.read()).convert("L")
                img.thumbnail((64, 64))
                m = ImageStat.Stat(img).mean[0] / 255.0
                strength = fl.get("_Ao2Occlusion", 1.0)
                f = 1.0 - strength * (1.0 - m)
                e["color"] = [round(e["color"][i] * f, 5) for i in range(3)] + [e["color"][3]]
                e["notes"] = "UV1 occlusion map folded into the color (mean %.2f)" % m
        if "_EMISSION" in kw or fl.get("_Emission", 0) > 0.5:
            ec = col.get("_EmissionColor")
            if ec and (ec["r"] + ec["g"] + ec["b"]) > 0:
                e["emission"] = [round(ec["r"], 4), round(ec["g"], 4), round(ec["b"], 4)]
                e["emissionIntensity"] = round(fl.get("_EmissionWeight", 1.0), 4)
                em = tex.get("_EmissionMap")
                if em is not None and level.res(em["m_Texture"], mat_obj.assets_file) is not None:
                    e["emissionMap"] = reg.add(mat_obj, em, False)
        if "Transmission" in shader or "TwoSided" in shader:
            cutout = True
            e["cull"] = 0
        if "_Cull" in fl:
            e["cull"] = int(fl["_Cull"])
        if "Particles" in shader:
            e["fallback"] = True
            e["notes"] = "particle shader: not mapped"
    elif shader.startswith("NatureManufacture Shaders/Tree Bark"):
        base_from("_MainTex")
        e["color"] = _rgba(col.get("_Color"))
        normal_from("_BumpMap")
        pm = tex.get("_MetalicRAOGSmothnessA")
        if pm and level.res(pm["m_Texture"], mat_obj.assets_file) is not None:
            e["pbr"] = reg.add(mat_obj, pm, True, "nm_bark")
            e["orm"] = [1.0, 1.0, 1.0]
    elif shader.startswith("NatureManufacture Shaders/Tree_Leaves"):
        base_from("_MainTex")
        e["color"] = _rgba(col.get("_Color"))
        normal_from("_BumpMap")
        pm = tex.get("_AmbientOcclusionGSmoothnessA")
        if pm and level.res(pm["m_Texture"], mat_obj.assets_file) is not None:
            e["pbr"] = reg.add(mat_obj, pm, True, "nm_leaves")
            e["orm"] = [1.0, 1.0, 0.0]
        cutout = True
        e["cull"] = 0
        e["cutoff"] = round(fl.get("_Cutoff", 0.5), 4)
    elif shader.startswith("NatureManufacture Shaders/Cross"):
        base_from("_MainTex")
        e["color"] = _rgba(col.get("_Color"))
        normal_from("_BumpMap")
        sm = fl.get("_Smooothness", fl.get("_Glossiness", 0.1))
        e["orm"] = [1.0, round(1.0 - min(1.0, max(0.0, sm)), 4), 0.0]
        cutout = True
        e["cull"] = 0
        e["cutoff"] = round(fl.get("_MaskClipValue", fl.get("_Cutoff", 0.5)), 4)
    elif shader in ("Standard", "Standard (Specular setup)", "Legacy Shaders/Diffuse", "Legacy Shaders/Bumped Diffuse"):
        base_from("_MainTex")
        e["color"] = _rgba(col.get("_Color"))
        normal_from("_BumpMap")
        e["orm"] = [1.0, round(1.0 - fl.get("_Glossiness", 0.3), 4), round(fl.get("_Metallic", 0.0), 4)]
    else:
        e["fallback"] = True
        e["notes"] = "unmapped shader %s" % shader
        e["color"] = _rgba(col.get("_Color"), (0.6, 0.6, 0.6, 1))
    if shader.startswith("NatureManufacture Shaders/"):
        # 2.11: the shader's wind values, as H3VR's material has them (for a later version; not used by 4.3)
        e["wind"] = {k: (round(v, 6) if isinstance(v, (int, float)) else [round(v[c], 6) for c in "rgba"])
                     for k, v in list(fl.items()) + list(col.items()) if k.startswith("_Wind")}
    if cutout:
        e["cutoff"] = round(e["cutoff"] if e["cutoff"] != 0.5 else fl.get("_Cutoff", 0.5), 4)
        e["template"] = "CUT_PBR_N" if e["normal"] >= 0 else "CUT_ROUGH"
        if e["template"] == "CUT_ROUGH":
            e["pbr"] = -1
    else:
        emit = e["emissionIntensity"] > 0
        e["template"] = ("PBR_N" if e["normal"] >= 0 else "PBR") + ("_EMIT" if emit else "")
        # opaque: the base map's alpha means nothing to Footlong Standard's PBR-map mode, but H3VR's albedo alphas hold
        # smoothness or masks; give opaque materials a copy with alpha 1 so nothing downstream can read it
        if e["base"] >= 0 and tex.get("_MainTex") is not None:
            ent = reg.order[e["base"]]
            if ent.get("obj") is not None and int(ent["obj"].read().m_TextureFormat) in (T.DXT5, T.DXT5C):
                e["base"] = reg.add(mat_obj, tex.get("_MainTex"), False, "opaque_alpha")
    if e["pbr"] < 0 and e["orm"][2] > 0.5:
        # a metal set by a float: the same as a mostly-metal map above
        e["notes"] = "metal %.2f: metal off so it is not black in URP" % e["orm"][2]
        e["orm"][2] = 0.0
    e["kind"] = "cutout" if cutout else "opaque"
    return e


# ---------------------------------------------------------------- packed-map conversions to ORM (R occ, G rough, B metal)
def convert_packed(img, mode):
    """img: RGBA PIL image (Unity row order) -> ORM RGB image"""
    r, g, b, a = img.split()
    if mode == "alloy_spec":          # Alloy: R metal, G AO, B specularity, A roughness
        return Image.merge("RGB", (g, a, r))
    if mode == "nm_bark":             # NatureManufacture: R metallic, G AO, A smoothness
        return Image.merge("RGB", (g, ImageOps.invert(a), r))
    if mode == "nm_leaves":           # NatureManufacture leaves: G AO, A smoothness
        return Image.merge("RGB", (g, ImageOps.invert(a), Image.new("L", img.size, 0)))
    raise ValueError(mode)

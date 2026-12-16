"""H3VR's flashlight attachments (4.3, extractor 2.11.0), read from the player's own H3VR install for the Vendo.

The six lights are the FVRFireArmAttachments of assets_resources_objectids_weaponry_attachments whose interface is a
LaserLightAttachment with a visible light and no laser, on H3VR's Picatinny mount (Type 0). Each one's prefab has the
same layout: the body meshes, an attach sensor box, physics boxes, the switched-off "_Interface" (LaserLightAttachment:
the settings, the Light, the LightParts object), the LightParts object (H3VR's spot light, a volumetric cone, and a lens
glow sphere), a Flashlight_Focus on "FlashlightFore", and the PoseOverride H3VR holds it by. Everything is read as Unity
serialized it (the bundle keeps type trees); the click sounds are LaserLightUI's (resources.assets, raw bytes, the
field order of FistVR.LaserLightUI).

Output, all under lights/ (kept apart from the levels' files, so a level loads none of it):
  lights/lights.json      the six lights (parts in the prefab root's space, the light, settings, sounds), and their own
                          textures, materials, meshes, and sounds tables
  lights/meshes.bin       their meshes (the levels' format)
  lights/tex/NNN.f45t     their textures (the levels' format)
  lights/sfx/*.wav        the attach, detach, and switch sounds
Nothing is written when the bundle or a prefab is not as expected; the levels convert as before (one warning)."""
import json
import math
import os
import re
import struct

from . import h1script as H
from . import materials as M
from . import meshes as MS
from . import scene as S
from . import textures as T
from . import umath

BUNDLE = "assets_resources_objectids_weaponry_attachments"
PREFABS = ("TacticalFlashLight", "KleshFlashLight", "SureGlowFlashLight", "CompactFlashlight1", "CompactFlashlight2",
           "ScoutFlashLight")
DIR = "lights"
LIGHTS_FORMAT = 1
# FistVR.FVRFireArmAttachementMountType.Picatinny
PICATINNY = 0
# FistVR.LightAttachmentMode: 0 Off, 1 LightVisibleContinuous, 2 LightVisibleStrobing, 3 LightIRContinuous
# FistVR.FVRPooledAudioType 10 = GenericClose (LaserLightAttachment and FVRFireArmAttachmentInterface play through it)
POOL = "GenericClose"
# Unity's built-in meshes ("unity default resources"), as extract.builtin_renderer knows them
BUILTIN = {10202: "Cube", 10206: "Cylinder", 10207: "Sphere", 10208: "Capsule", 10209: "Plane", 10210: "Quad"}


def _r(v, n=5):
    return round(float(v), n)


def _pose(m):
    p, q, s = umath.decompose(m)
    return [_r(x) for x in p], [_r(x, 6) for x in q], [_r(x) for x in s]


def _col(c):
    return [_r(c["r"], 4), _r(c["g"], 4), _r(c["b"], 4), _r(c["a"], 4)]


def _v2(v):
    return [_r(v["x"], 4), _r(v["y"], 4)]


def _audio_tt(ev):
    """an AudioEvent from a type tree: (clip pptrs, volume, pitch)"""
    return dict(clips=[(c["m_FileID"], c["m_PathID"]) for c in ev["Clips"]], volume=[ev["VolumeRange"]["x"], ev["VolumeRange"]["y"]],
                pitch=[ev["PitchRange"]["x"], ev["PitchRange"]["y"]])


class _Out:
    """the lights' own tables (textures, materials, meshes, sounds) and files under lights/"""

    def __init__(self, ex, lv):
        from .extract import Extractor
        self.ex = ex
        # a second extractor for its material classification and mesh store only: its tables are the lights' own
        self.x = Extractor(ex.install, ex.out, ex.opts, ex.log)
        self.x.reg = M.TexRegistry(lv)
        self.x.written = ex.written
        self.sfx, self.sfx_by_key = [], {}
        self.glows = []

    def clip(self, lv, sf, pp):
        """a clip of an AudioEvent written as lights/sfx/<name>.wav; its index, or -1"""
        fid, pid = pp
        if not pid:
            return -1
        f = lv.file_of(sf, fid)
        o = f.objects.get(pid) if f else None
        if o is None or o.type.name != "AudioClip":
            return -1
        k = lv.key(o)
        if k in self.sfx_by_key:
            return self.sfx_by_key[k]
        c = o.read()
        try:
            from . import fmodpcm
            r = c.m_Resource
            raw = T.read_stream(r.m_Source, r.m_Offset, r.m_Size, c.object_reader.assets_file) if r and r.m_Source else bytes(c.m_AudioData)
            wav = raw if raw[:4] == b"RIFF" else fmodpcm.fsb_to_wav(raw)[0]
        except Exception as e:
            self.ex.warn(f"flashlight sound {c.m_Name}: cannot decode ({e}); that sound stays silent")
            self.sfx_by_key[k] = -1
            return -1
        name = re.sub(r"[^A-Za-z0-9_.-]", "_", c.m_Name)
        fname = "%s/sfx/%s.wav" % (DIR, name)
        self.ex.write_bytes(fname, bytes(wav))
        idx = len(self.sfx)
        self.sfx.append(dict(id=idx, name=c.m_Name, file=fname, length=_r(getattr(c, "m_Length", 0.0), 3), bytes=len(wav)))
        self.sfx_by_key[k] = idx
        return idx

    def audio(self, lv, sf, ev):
        return dict(clips=[i for i in (self.clip(lv, sf, p) for p in ev["clips"]) if i >= 0],
                    volume=[_r(x) for x in ev["volume"]], pitch=[_r(x) for x in ev["pitch"]])

    def write(self, doc):
        """textures, meshes, and lights.json"""
        texs = []
        for e in self.x.reg.order:
            fname = "%s/tex/%03d.f45t" % (DIR, e["id"])
            if e["convert"] == "opaque_alpha":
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
            self.ex.write_bytes(fname, T.pack_f45t(fmt, w, h, mips, data, e["linear"]))
            texs.append(dict(id=e["id"], file=fname, name=e["name"], src=e["src"], width=w, height=h, format=T.NAMES.get(fmt, str(fmt)),
                             unity_format=fmt, mips=mips, linear=e["linear"], convert=e["convert"], bytes=len(data)))
        p = os.path.join(self.ex.out, DIR, "meshes.bin")
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p + ".tmp", "wb") as f:
            for pad, blob in self.x.mesh_blobs:
                f.write(b"\0" * pad)
                f.write(blob)
        os.replace(p + ".tmp", p)
        self.ex.written[DIR + "/meshes.bin"] = os.path.getsize(p)
        doc.update(textures=texs, materials=self.x.materials, meshes=self.x.mesh_index, sfx=self.sfx)
        self.ex.write_bytes(DIR + "/lights.json", json.dumps(doc, indent=1).encode("utf-8"))
        return texs


def _open(install):
    import UnityPy
    env = UnityPy.load(os.path.join(install, "h3vr_Data", "StreamingAssets", BUNDLE))
    files = {}
    for f in env.files.values():
        for sub in getattr(f, "files", {}).values():
            if hasattr(sub, "objects"):
                files[sub.name.replace("\\", "/").split("/")[-1]] = sub
    return env, S.Level(files, next(iter(files)))


def _walk(lv, g):
    yield g
    for c in lv.children(g):
        yield from _walk(lv, c)


def _go_of(lv, pp):
    """game object id of a Transform / GameObject / Component PPtr in the bundle (or None)"""
    pid = pp["m_PathID"] if pp else 0
    if not pid:
        return None
    if pid in lv.trs:
        return lv.go_of_tr(pid)
    if pid in lv.gos:
        return pid
    o = lv.O.get(pid)
    if o is None:
        return None
    try:
        return o.read_typetree()["m_GameObject"]["m_PathID"]
    except Exception:
        return struct.unpack_from("<iq", o.get_raw_data(), 0)[1]


def _script(lv, g, cls):
    for c, mb in lv.scripts(g):
        if c == cls:
            return mb
    return None


def cookie_profile(lv, light_tt):
    """the cookie's brightness (RGB mean, 0..1) at 11 radii from its center (0) to the cone's edge (1); None without one.
    H3VR's spot light takes its whole angular falloff from the cookie; URP's spot in H3VR2 has no cookies (its pipeline
    asset has them off), so the plugin fits URP's inner angle to this profile."""
    pp = light_tt.get("m_Cookie")
    o = lv.res(pp) if pp and pp["m_PathID"] else None
    if o is None:
        return None, None
    tex = o.read()
    img = T.level0_image(tex).convert("RGBA")
    w, h = img.size
    px = img.load()
    out = []
    for i in range(11):
        r = i / 10.0
        acc = 0.0
        for k in range(72):
            a = 2 * math.pi * k / 72
            x = min(w - 1, max(0, int((0.5 + 0.5 * r * math.cos(a) * 0.999) * w)))
            y = min(h - 1, max(0, int((0.5 + 0.5 * r * math.sin(a) * 0.999) * h)))
            c = px[x, y]
            acc += (c[0] + c[1] + c[2]) / (3 * 255.0)
        out.append(_r(acc / 72, 4))
    return tex.m_Name, out


def _click_events(files, out, log):
    """LaserLightUI's AudEvent_Click and AudEvent_Clack (resources.assets, raw bytes): the switch sounds of every
    LaserLightAttachment (ToggleSavedSettingActive plays Click when turning on, Clack when turning off)"""
    sf = files.get("resources.assets")
    if sf is None:
        return None
    lv = S.Level({k: v for k, v in files.items()}, "resources.assets")
    for pid, o in lv.O.items():
        if o.type.name != "MonoBehaviour" or lv.script_class(o) != "LaserLightUI":
            continue
        r = H.R(S.Level.mb_fields(o))
        for _ in range(8):          # six Texts, two GameObjects
            r.pptr()
        click = H.audio_event(r)
        clack = H.audio_event(r)
        r.end("LaserLightUI")
        return dict(click=out.audio(lv, o.assets_file, click), clack=out.audio(lv, o.assets_file, clack))
    return None


def extract(ex, install, files, log):
    """writes lights/ and returns a summary for the log and the report, or None (with a warning) when nothing is written"""
    try:
        env, lv = _open(install)
    except Exception as e:
        ex.warn(f"H3VR's attachments could not be opened ({e}); the flashlights are not converted")
        return None
    roots = {lv.gos[g]["m_Name"]: g for g in lv.roots()}
    out = _Out(ex, lv)
    lights = []
    for name in PREFABS:
        root = roots.get(name)
        if root is None:
            ex.warn(f"flashlight {name}: not in {BUNDLE}; it is left out")
            continue
        try:
            d = _light(ex, lv, root, out)
        except Exception as e:
            ex.warn(f"flashlight {name}: not as expected ({e.__class__.__name__}: {e}); it is left out")
            continue
        if d is not None:
            lights.append(d)
    if not lights:
        ex.warn("no flashlight could be converted; the Vendo has none")
        return None
    toggle = None
    try:
        toggle = _click_events(files, out, log)
    except Exception as e:
        ex.warn(f"the flashlights' switch sounds could not be read ({e}); they switch silently")
    doc = dict(format=LIGHTS_FORMAT, pool=POOL, toggle=toggle, lights=lights,
               note="H3VR's flashlight attachments, converted from the player's own H3VR install. Do not redistribute.")
    texs = out.write(doc)
    size = sum(t["bytes"] for t in texs) + ex.written.get(DIR + "/meshes.bin", 0) + sum(s["bytes"] for s in out.sfx)
    log(f"  flashlights: {len(lights)} ({', '.join(l['name'] for l in lights)}); {len(texs)} textures, {len(out.x.materials)} materials, "
        f"{len(out.x.mesh_index)} meshes, {len(out.sfx)} sounds, {size / 1e6:.1f} MB")
    del env
    return dict(count=len(lights), names=[l["name"] for l in lights], textures=len(texs), materials=len(out.x.materials),
                meshes=len(out.x.mesh_index), sounds=len(out.sfx), bytes=size)


def _light(ex, lv, root, out):
    sf = None
    att = _script(lv, root, "FVRFireArmAttachment")
    if att is None:
        raise ValueError("no FVRFireArmAttachment")
    at = att.read_typetree()
    sf = att.assets_file
    if at.get("Type") != PICATINNY:
        raise ValueError(f"mount type {at.get('Type')}, not Picatinny")
    rinv = umath.inverse(lv.world_of_go(root))

    def rel(g):
        return umath.mul(rinv, lv.world_of_go(g))

    def node(g):
        return lv.path(g)[len(lv.path(root)) + 1:] if g != root else ""

    iface_g = _go_of(lv, at["AttachmentInterface"])
    iface = _script(lv, iface_g, "LaserLightAttachment") if iface_g else None
    if iface is None:
        raise ValueError("its interface is not a LaserLightAttachment")
    it = iface.read_typetree()
    if it.get("LL", {}).get("m_PathID"):
        raise ValueError("it has a laser (not a flashlight)")
    light_g = _go_of(lv, it["Light"])
    parts_g = _go_of(lv, it["LightParts"])
    if light_g is None or parts_g is None:
        raise ValueError("no Light or LightParts")
    lt = lv.component(light_g, "Light").read_typetree()
    if lt["m_Type"] != 0:
        raise ValueError(f"light type {lt['m_Type']}, not a spot")
    settings = [dict(name=s["DisplayName"], laserMode=s["LaserMode"], lightMode=s["LightMode"], intensity=_v2(s["LightIntensityRange"]),
                     angle=_v2(s["LightAngleRange"]), range=_r(s["LightRange"], 4)) for s in it["Settings"]]
    if not any(s["lightMode"] == 1 for s in settings) or any(s["laserMode"] != 0 for s in settings):
        raise ValueError("its settings are not those of a visible flashlight")
    # the body: every enabled renderer of the prefab (the switched-off LightParts included: it is switched by the light),
    # in the root's space, each marked with whether it belongs to LightParts
    parts_set = set(_walk(lv, parts_g))

    def live(g):
        """active in the prefab, LightParts counted as on (the light switches it)"""
        for a in lv.ancestors(g):
            if not lv.gos[a].get("m_IsActive", 1) and a not in parts_set:
                return False
            if a == root:
                break
        return True

    rends, cols = [], []
    for g in _walk(lv, root):
        if g == iface_g or iface_g in lv.ancestors(g) or not live(g):
            continue
        mr, mf = lv.component(g, "MeshRenderer"), lv.component(g, "MeshFilter")
        if mr is not None and mf is not None:
            t = mr.read_typetree()
            mpp = mf.read_typetree()["m_Mesh"]
            mo = lv.res(mpp)
            prim = BUILTIN.get(mpp["m_PathID"]) if mo is None and mpp["m_FileID"] else None
            if t["m_Enabled"] and prim is not None:
                # one of Unity's own meshes (the lens glow is Unity's sphere): recorded by name, made by the plugin
                mats, glow = [], None
                for m in t["m_Materials"][:1]:
                    mo2 = lv.res(m)
                    shn = lv.shader_name(mo2) if mo2 is not None else ""
                    if mo2 is not None and shn.startswith(("Alloy/Particles", "Particles/")):
                        glow = _glow(lv, mo2, shn, out)
                        mats.append(-1)
                    else:
                        mats.append(out.x.material_for(lv, mo2) if mo2 is not None else -1)
                p, q, s = _pose(rel(g))
                rends.append(dict(name=lv.gos[g]["m_Name"], node=node(g), mesh=-1, primitive=prim, pos=p, rot=q, scale=s, mats=mats,
                                  glow=glow, parts=g in parts_set, tris=0))
            if t["m_Enabled"] and mo is not None:
                md = MS.extract(out.x.mcache, mo, matrix=rel(g))
                if md.vcount:
                    if not md.nrm:
                        MS.fix_normals(md)
                    mats, glow = [], None
                    for m in t["m_Materials"][:max(1, len(md.subs))]:
                        mo2 = lv.res(m)
                        if mo2 is None:
                            mats.append(-1)
                            continue
                        shn = lv.shader_name(mo2)
                        if shn.startswith(("Alloy/Particles", "Particles/")):
                            glow = _glow(lv, mo2, shn, out)
                            mats.append(-1)
                        else:
                            mats.append(out.x.material_for(lv, mo2))
                    mid = out.x.store_mesh(md)
                    rends.append(dict(name=lv.gos[g]["m_Name"], node=node(g), mesh=mid, mats=mats, glow=glow, parts=g in parts_set,
                                      tris=md.tris))
        for c in lv.components(g):
            tn = c.type.name
            if tn not in ("BoxCollider", "SphereCollider", "CapsuleCollider"):
                continue
            ct = c.read_typetree()
            if not ct["m_Enabled"] or ct.get("m_IsTrigger") or g in parts_set:
                continue
            p, q, s = _pose(rel(g))
            e = dict(name=lv.gos[g]["m_Name"], node=node(g), type=tn[:-8].lower(), pos=p, rot=q, scale=s,
                     center=[_r(ct["m_Center"][k]) for k in "xyz"])
            if tn == "BoxCollider":
                e["size"] = [_r(ct["m_Size"][k]) for k in "xyz"]
            elif tn == "SphereCollider":
                e["radius"] = _r(ct["m_Radius"])
            else:
                e.update(radius=_r(ct["m_Radius"]), height=_r(ct["m_Height"]), direction=ct["m_Direction"])
            cols.append(e)
    if not rends or not cols:
        raise ValueError("no body or no colliders")
    # H3VR's attach sensor (FVRFireArmAttachmentSensor: a trigger box that finds the mount)
    sensor = None
    sg = _go_of(lv, at["Sensor"])
    if sg is not None:
        bc = lv.component(sg, "BoxCollider")
        if bc is not None:
            bt = bc.read_typetree()
            p, q, s = _pose(rel(sg))
            sensor = dict(node=node(sg), pos=p, rot=q, scale=s, center=[_r(bt["m_Center"][k]) for k in "xyz"], size=[_r(bt["m_Size"][k]) for k in "xyz"])
    # the light (Unity's own values; its color as H3VR's Light stores it, its alpha being AlloyAreaLight's bookkeeping)
    lp, lq, _ = _pose(rel(light_g))
    cname, prof = cookie_profile(lv, lt)
    light = dict(node=node(light_g), pos=lp, rot=lq, color=_col(lt["m_Color"])[:3], intensity=_r(lt["m_Intensity"], 4),
                 range=_r(lt["m_Range"], 4), spotAngle=_r(lt["m_SpotAngle"], 4), shadows=lt["m_Shadows"]["m_Type"],
                 renderMode=lt["m_RenderMode"], cookie=cname, cookieProfile=prof)
    # Flashlight_Focus (the bezel H3VR twists to narrow the beam)
    focus = None
    for g in _walk(lv, root):
        fmb = _script(lv, g, "Flashlight_Focus")
        if fmb is not None:
            ft = fmb.read_typetree()
            p, q, _ = _pose(rel(g))
            focus = dict(node=node(g), pos=p, rot=q, screw=_v2(ft["ScrewRange"]))
            break
    po = None
    pg = _go_of(lv, at["PoseOverride"])
    if pg is not None:
        p, q, _ = _pose(rel(pg))
        po = dict(pos=p, rot=q)
    rbt = lv.component(root, "Rigidbody")
    rb = rbt.read_typetree() if rbt is not None else dict(m_Mass=0.2, m_Drag=0.1, m_AngularDrag=0.05)
    # the body's extent in the root's space (renderers, LightParts left out): the attach point's rail footprint
    mn, mx = [1e9] * 3, [-1e9] * 3
    for r in rends:
        if r["parts"] or r["mesh"] < 0:
            continue
        b = out.x.mesh_index[r["mesh"]]["bounds"]
        mn = [min(mn[k], b[k]) for k in range(3)]
        mx = [max(mx[k], b[3 + k]) for k in range(3)]
    from .flinger import display_name
    disp, item = display_name(lv, root)
    w = None
    pp = at.get("ObjectWrapper")
    if pp and pp.get("m_PathID"):
        wo = lv.res(pp, sf)
        w = wo.read_typetree() if wo is not None else None
    return dict(prefab=lv.gos[root]["m_Name"], id=item or lv.gos[root]["m_Name"], name=disp or lv.gos[root]["m_Name"],
                spawnerId=(w or {}).get("SpawnedFromId"), mount="Picatinny", biDirectional=bool(at["IsBiDirectional"]),
                mass=_r(rb["m_Mass"]), drag=_r(rb["m_Drag"]), angularDrag=_r(rb["m_AngularDrag"]),
                renderers=rends, colliders=cols, sensor=sensor, light=light, partsNode=node(parts_g),
                settings=settings, settingsIndex=it["SettingsIndex"], savedSetting=1 if len(settings) > 0 else 0,
                widthRange=_v2(it["LightWidthRange"]), focus=focus, poseOverride=po, bounds=[_r(v) for v in mn + mx],
                attach=out.audio(lv, sf, _audio_tt(at["AudClipAttach"])), detach=out.audio(lv, sf, _audio_tt(at["AudClipDettach"])),
                attachOverride=dict(volume=[0.2, 0.2], pitch=[1.0, 1.1]))


def _glow(lv, mo, shn, out):
    """an Alloy particle material on a mesh (the volumetric cone, the lens glow): unlit, its texture, its tint"""
    mt = mo.read_typetree()
    tex = {k: v for k, v in mt["m_SavedProperties"]["m_TexEnvs"]}
    cols = {k: v for k, v in mt["m_SavedProperties"]["m_Colors"]}
    t = tex.get("_MainTex")
    tid = out.x.reg.add(mo, t, False) if t is not None else -1
    c = cols.get("_TintColor") or cols.get("_Color")
    st = [_r(t["m_Scale"]["x"]), _r(t["m_Scale"]["y"]), _r(t["m_Offset"]["x"]), _r(t["m_Offset"]["y"])] if t else [1, 1, 0, 0]
    return dict(material=mt["m_Name"], shader=shn, texture=tid, st=st, tint=_col(c) if c else [1, 1, 1, 1],
                tintScale=2.0 if "_TintColor" in cols else 1.0,
                blend="additive" if "Additive" in shn else ("premultiply" if "Premultiply" in shn else "alpha"))


def verify(cache, bad):
    """the lights' files: every reference in range, every texture and mesh readable (called by verify.py)"""
    p = os.path.join(cache, DIR, "lights.json")
    if not os.path.isfile(p):
        return 0
    doc = json.load(open(p, encoding="utf-8"))
    ntex, nmat, nmesh, nsfx = len(doc["textures"]), len(doc["materials"]), len(doc["meshes"]), len(doc["sfx"])
    for t in doc["textures"]:
        try:
            h = T.read_f45t(open(os.path.join(cache, t["file"]), "rb").read())
            if len(h["data"]) != T.chain_size(h["format"], h["width"], h["height"], h["mips"]):
                bad(f"{t['file']}: wrong data size")
        except Exception as e:
            bad(f"{t['file']}: {e}")
    for m in doc["materials"]:
        for k in ("base", "normal", "pbr"):
            if m.get(k, -1) >= ntex:
                bad(f"flashlight material {m['name']}: {k} out of range")
    mb = os.path.join(cache, DIR, "meshes.bin")
    size = os.path.getsize(mb) if os.path.isfile(mb) else -1
    with open(mb, "rb") as f:
        for m in doc["meshes"]:
            if m["off"] + m["len"] > size:
                bad(f"flashlight mesh {m['id']}: past the end of lights/meshes.bin")
                continue
            f.seek(m["off"])
            u = MS.unpack(f.read(m["len"]), m["v"], m["flags"], m["i"])
            if u["idx"] and max(u["idx"]) >= m["v"]:
                bad(f"flashlight mesh {m['id']}: index out of range")
    for s in doc["sfx"]:
        if not os.path.isfile(os.path.join(cache, s["file"])):
            bad(f"{s['file']} missing")
    for L in doc["lights"]:
        for r in L["renderers"]:
            if not 0 <= r["mesh"] < nmesh and not (r["mesh"] == -1 and r.get("primitive") in BUILTIN.values()):
                bad(f"{L['name']}: renderer {r['name']} mesh out of range")
            for mi in r["mats"]:
                if mi >= nmat:
                    bad(f"{L['name']}: renderer {r['name']} material out of range")
            if r.get("glow") and r["glow"]["texture"] >= ntex:
                bad(f"{L['name']}: glow texture out of range")
        for a in (L["attach"], L["detach"]):
            if any(not 0 <= c < nsfx for c in a["clips"]):
                bad(f"{L['name']}: attach sound out of range")
        if not L["settings"] or not L["light"]:
            bad(f"{L['name']}: no settings or no light")
    return len(doc["lights"])

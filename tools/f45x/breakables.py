"""H3VR's breakable props (cache format 4): UberShatterable trees (clay pots, clay pigeons, the wooden standees' parts),
the soda can's states, their shatter sounds and particle effects, read from the player's own H3VR install.

What the plugin needs to re-run H3VR's own rules (FistVR.UberShatterable.Damage / OnCollisionEnter / Shatter and
FistVR.SodaCan.Damage, read from H3VR's Assembly-CSharp):
  shatter entries   one per UberShatterable: the body it lives in, its node (prefab-relative path), Core node, collider
                    node, integrity, damage multipliers and cut-offs per class (projectile, melee, explosive,
                    collision), force flags, shard bodies, pass-through targets, effects to spawn (with their points),
                    and the shatter sound (clips, volume and pitch ranges)
  fx                particle-system prefabs (H3VR's Targets_destructive_* and soda effects): every system's modules
                    (curves and gradients kept as data), renderer mode, material (billboard texture + tint, or one of
                    the level's materials for mesh particles), meshes, and an AudioSource if the prefab has one
  sfx               the clips, decoded to WAV (sfx/<name>.wav)"""
import re

from . import h1script as H
from . import meshes as MS
from . import scene as S
from . import textures as T

MODULES = ("InitialModule", "ShapeModule", "EmissionModule", "SizeModule", "RotationModule", "ColorModule", "UVModule",
           "VelocityModule", "InheritVelocityModule", "ForceModule", "ExternalForcesModule", "ClampVelocityModule",
           "NoiseModule", "SizeBySpeedModule", "RotationBySpeedModule", "ColorBySpeedModule", "CollisionModule",
           "SubModule", "LightsModule", "TrailModule", "TriggerModule", "CustomDataModule")


def _r(v, n=5):
    return round(float(v), n)


def _anim(c):
    return [[_r(k["time"]), _r(k["value"]), _r(k["inSlope"]), _r(k["outSlope"])] for k in c["m_Curve"]]


def _grad(g):
    nc, na = g.get("m_NumColorKeys", 2), g.get("m_NumAlphaKeys", 2)
    cols = [[_r(g["ctime%d" % i] / 65535.0), _r(g["key%d" % i]["r"]), _r(g["key%d" % i]["g"]), _r(g["key%d" % i]["b"])] for i in range(nc)]
    alph = [[_r(g["atime%d" % i] / 65535.0), _r(g["key%d" % i]["a"])] for i in range(na)]
    return {"c": cols, "a": alph, "mode": g.get("m_Mode", 0)}


def _col(c):
    return [_r(c["r"]), _r(c["g"]), _r(c["b"]), _r(c["a"])]


def convert(v):
    """typetree values -> compact JSON: MinMaxCurve {m s n c d}, MinMaxGradient {m a b g h}, AnimationCurve [[t v i o]]"""
    if isinstance(v, dict):
        if "minMaxState" in v and "maxCurve" in v:
            out = {"m": v["minMaxState"], "s": _r(v.get("scalar", 1.0)), "n": _r(v.get("minScalar", v.get("scalar", 1.0)))}
            if v["minMaxState"] in (1, 2):
                out["c"] = _anim(v["maxCurve"])
            if v["minMaxState"] == 2:
                out["d"] = _anim(v["minCurve"])
            return out
        if "minMaxState" in v and "maxGradient" in v:
            return {"m": v["minMaxState"], "a": _col(v["maxColor"]), "b": _col(v["minColor"]),
                    "g": _grad(v["maxGradient"]), "h": _grad(v["minGradient"])}
        if "m_Curve" in v:
            return _anim(v)
        if set(v.keys()) == {"m_FileID", "m_PathID"}:
            return None
        if set(v.keys()) >= {"x", "y", "z"} and len(v) <= 4:
            return [_r(v[k]) for k in ("x", "y", "z", "w") if k in v]
        if set(v.keys()) == {"r", "g", "b", "a"}:
            return _col(v)
        return {k: convert(x) for k, x in v.items()}
    if isinstance(v, list):
        return [convert(x) for x in v]
    if isinstance(v, float):
        return _r(v)
    return v


class Breakables:
    def __init__(self, ex, lv):
        self.ex, self.lv = ex, lv
        self.fx = []                  # fx prefab entries
        self.fx_by_root = {}
        self.sfx = []                 # {name, file, length, bytes}
        self.sfx_by_key = {}
        self.fx_tex = []              # texture ids used only by particle billboards (kept when pruning)

    # ------------------------------------------------------------------------------------------- sounds
    def clip(self, pp, sf, lv=None):
        fid, pid = pp
        if not pid:
            return -1
        lv = lv or self.lv
        f = lv.file_of(sf, fid)
        o = f.objects.get(pid) if f else None
        if o is None or o.type.name != "AudioClip":
            return -1
        k = self.lv.key(o)
        if k in self.sfx_by_key:
            return self.sfx_by_key[k]
        c = o.read()
        try:
            from . import fmodpcm
            r = c.m_Resource
            raw = T.read_stream(r.m_Source, r.m_Offset, r.m_Size, c.object_reader.assets_file) if r and r.m_Source else bytes(c.m_AudioData)
            wav = raw if raw[:4] == b"RIFF" else fmodpcm.fsb_to_wav(raw)[0]
        except Exception as e:
            self.ex.warn(f"sound {c.m_Name}: cannot decode ({e}); that sound stays silent")
            self.sfx_by_key[k] = -1
            return -1
        name = re.sub(r"[^A-Za-z0-9_.-]", "_", c.m_Name)
        fname = "sfx/%s.wav" % name
        self.ex.write_bytes(fname, bytes(wav))
        idx = len(self.sfx)
        self.sfx.append(dict(id=idx, name=c.m_Name, file=fname, length=_r(getattr(c, "m_Length", 0.0), 3), bytes=len(wav)))
        self.sfx_by_key[k] = idx
        return idx

    def audio_event(self, a, sf, lv=None):
        return dict(clips=[i for i in (self.clip(p, sf, lv) for p in a["clips"]) if i >= 0],
                    volume=[_r(x) for x in a["volume"]], pitch=[_r(x) for x in a["pitch"]])

    # ------------------------------------------------------------------------------------------- particle effects
    def fx_prefab(self, gid):
        """index of the fx entry for a particle prefab (a root game object of the bundle)"""
        if gid in self.fx_by_root:
            return self.fx_by_root[gid]
        lv = self.lv
        systems, audio = [], None
        root_w = lv.world_of_go(gid)
        from . import umath
        rinv = umath.inverse(root_w)

        def walk(g, rel):
            ps = lv.component(g, "ParticleSystem")
            if ps is not None and lv.gos[g].get("m_IsActive", 1):
                systems.append(self.system(g, ps, umath.mul(rinv, lv.world_of_go(g)), rel))
            for c in lv.children(g):
                if lv.gos[c].get("m_IsActive", 1):
                    walk(c, (rel + "/" if rel else "") + lv.gos[c]["m_Name"])

        walk(gid, "")
        a = lv.component(gid, "AudioSource")
        if a is not None:
            t = a.read_typetree()
            sid = self.clip((t["m_audioClip"]["m_FileID"], t["m_audioClip"]["m_PathID"]), a.assets_file)
            pitch = None
            for cls, mb in lv.scripts(gid):
                if cls == "RandomPitchAwake":
                    f = S.Level.mb_fields(mb)
                    if len(f) == 8:
                        import struct
                        pitch = [_r(x) for x in struct.unpack("<2f", f)]
            audio = dict(clip=sid, randomPitch=pitch, playOnAwake=bool(t["m_PlayOnAwake"]), loop=bool(t["Loop"]), **source_settings(t))
        kill = None
        for cls, mb in lv.scripts(gid):
            if cls == "KillAfter":
                f = S.Level.mb_fields(mb)
                if len(f) >= 4:
                    import struct
                    kill = _r(struct.unpack_from("<f", f, 0)[0])
        idx = len(self.fx)
        self.fx.append(dict(id=idx, name=lv.gos[gid]["m_Name"], systems=systems, audio=audio, killAfter=kill))
        self.fx_by_root[gid] = idx
        return idx

    def system(self, g, ps, rel_m, rel_path):
        from . import umath
        lv, ex = self.lv, self.ex
        t = ps.read_typetree()
        p, q, s = umath.decompose(rel_m)
        d = dict(node=rel_path, pos=[_r(x) for x in p], rot=[_r(x) for x in q], scale=[_r(x) for x in s],
                 duration=_r(t["lengthInSec"]), looping=bool(t["looping"]), prewarm=bool(t["prewarm"]),
                 playOnAwake=bool(t["playOnAwake"]), simulationSpeed=_r(t.get("simulationSpeed", 1.0)),
                 startDelay=convert(t["startDelay"]), worldSpace=bool(t["moveWithTransform"]), scalingMode=t["scalingMode"])
        mods = {}
        for m in MODULES:
            v = t.get(m)
            if isinstance(v, dict) and v.get("enabled"):
                mods[m] = convert(v)
        if "EmissionModule" in mods:
            em = t["EmissionModule"]
            mods["EmissionModule"]["bursts"] = [dict(time=_r(b["time"]), count=convert(b["countCurve"]) if "countCurve" in b else {"m": 0, "s": float(b.get("minCount", 0)), "n": float(b.get("minCount", 0))},
                                                     min=b.get("minCount"), max=b.get("maxCount"), cycles=b.get("cycleCount", 1),
                                                     interval=_r(b.get("repeatInterval", 0.01)))
                                                for b in em.get("m_Bursts", [])[:em.get("m_BurstCount", len(em.get("m_Bursts", [])))]]
        d["modules"] = mods
        r = lv.component(g, "ParticleSystemRenderer").read_typetree()
        rd = dict(mode=r["m_RenderMode"], sortMode=r["m_SortMode"], minSize=_r(r["m_MinParticleSize"]), maxSize=_r(r["m_MaxParticleSize"]),
                  lengthScale=_r(r["m_LengthScale"]), velocityScale=_r(r["m_VelocityScale"]), cameraVelocityScale=_r(r["m_CameraVelocityScale"]),
                  normalDirection=_r(r["m_NormalDirection"]), alignment=r.get("m_RenderAlignment", 0), sortingFudge=_r(r["m_SortingFudge"]))
        mats = [lv.res(m) for m in r["m_Materials"] if m["m_PathID"]]
        mo = mats[0] if mats else None
        if mo is not None:
            shn = lv.shader_name(mo)
            mt = mo.read_typetree()
            tex = {k: v for k, v in mt["m_SavedProperties"]["m_TexEnvs"]}
            cols = {k: v for k, v in mt["m_SavedProperties"]["m_Colors"]}
            fl = {k: v for k, v in mt["m_SavedProperties"]["m_Floats"]}
            rd["shader"] = shn
            rd["materialName"] = mt["m_Name"]
            if r["m_RenderMode"] == 4 or not shn.startswith(("Alloy/Particles", "Particles/")):
                rd["material"] = ex.material_for(lv, mo)        # a lit surface material (mesh particles): the level's own
            else:
                tid = ex.reg.add(mo, tex.get("_MainTex"), False)
                rd["texture"] = tid
                if tid >= 0:
                    self.fx_tex.append(rd)
                st = tex.get("_MainTex")
                rd["st"] = [_r(st["m_Scale"]["x"]), _r(st["m_Scale"]["y"]), _r(st["m_Offset"]["x"]), _r(st["m_Offset"]["y"])] if st else [1, 1, 0, 0]
                c = cols.get("_TintColor") or cols.get("_Color")
                rd["tint"] = _col(c) if c else [1, 1, 1, 1]
                rd["blend"] = "additive" if "Additive" in shn else ("premultiply" if "Premultiply" in shn else "alpha")
                rd["tintScale"] = 2.0 if "_TintColor" in cols else 1.0      # Unity's legacy particle shaders: 2 x tint x vertex x texture
                rd["softFactor"] = _r(fl.get("_InvFade", 1.0))
        if r["m_RenderMode"] == 4:
            ms = []
            for k in ("m_Mesh", "m_Mesh1", "m_Mesh2", "m_Mesh3"):
                o = lv.res(r[k]) if k in r and r[k]["m_PathID"] else None
                if o is not None:
                    md = MS.extract(ex.mcache, o)
                    if md.vcount:
                        if not md.nrm:
                            MS.fix_normals(md)
                        ms.append(ex.store_mesh(md))
            rd["meshes"] = ms
        d["renderer"] = rd
        return d


def rel_path(lv, root, g):
    rp, gp = lv.path(root), lv.path(g)
    return "" if gp == rp else gp[len(rp) + 1:]


def go_of(lv, sf, pp):
    """game object id for a PPtr to a GameObject or a component"""
    fid, pid = pp
    if not pid:
        return None
    f = lv.file_of(sf, fid)
    o = f.objects.get(pid) if f else None
    if o is None:
        return None
    if o.type.name == "GameObject":
        return pid
    if o.type.name in ("Transform", "RectTransform"):
        return lv.go_of_tr(pid)
    try:
        return o.read_typetree()["m_GameObject"]["m_PathID"]
    except Exception:
        try:
            import struct
            return struct.unpack_from("<iq", o.get_raw_data(), 0)[1]
        except Exception:
            return None


def source_settings(t):
    """an AudioSource's 3D settings (Unity's own fields): volume, pitch, distances, rolloff mode and custom curve, spread"""
    return dict(volume=_r(t["m_Volume"]), pitch=_r(t["m_Pitch"]), minDistance=_r(t["MinDistance"]), maxDistance=_r(t["MaxDistance"]),
                rolloff=t["rolloffMode"], curve=_anim(t["rolloffCustomCurve"]), spread=_r(t["spreadCustomCurve"]["m_Curve"][0]["value"]),
                spatial=_r(t["panLevelCustomCurve"]["m_Curve"][0]["value"]), doppler=_r(t["DopplerLevel"]), priority=t.get("Priority", 128))


def audio_pools(files):
    """H3VR's pooled audio sources (resources.assets PooledSource_<FVRPooledAudioType>): what SM.PlayCoreSound* plays
    through. name -> settings"""
    out = {}
    sf = files.get("resources.assets")
    if sf is None:
        return out
    for pid, o in sf.objects.items():
        if o.type.name != "AudioSource":
            continue
        try:
            t = o.read_typetree()
            g = sf.objects[t["m_GameObject"]["m_PathID"]].read_typetree()["m_Name"]
        except Exception:
            continue
        if g.startswith("PooledSource_"):
            out[g[len("PooledSource_"):]] = source_settings(t)
    return out


POOL_TYPES = {0: "Generic", 1: "GunShot", 2: "GunTail", 3: "GunMech", 4: "GunHand", 5: "Explosion", 6: "ExplosionTail",
              10: "GenericClose", 11: "GenericLongRange", 12: "GenericVeryLongRange", 20: "UIChirp", 30: "NPCShotNear",
              31: "NPCShotFarDistant", 32: "NPCHandling", 33: "NPCBarks", 40: "Casings", 41: "Impacts"}


def steel_entry(bk, lv, g, mb, body):
    """FistVR.ReactiveSteelTarget on `g` (body path given): the hit sound (clips, ranges, refire, pool)"""
    from . import h1script as H
    d = H.reactive_steel(S.Level.mb_fields(mb))
    return dict(body=body, node=lv.gos[g]["m_Name"], audio=bk.audio_event(d["HitEvent"], mb.assets_file, lv),
                refire=_r(d["HitSoundRefire"]), pool=POOL_TYPES.get(d["PoolType"], str(d["PoolType"])),
                forceJuice=d["AddForceJuice"], maxForce=_r(d["MaxForceImpulse"]), maxHoles=d["MaxHoles"])


def frag_blast(install, log):
    """H3VR's frag-grenade explosion (FistVR.Explosion on FragGrenadeExplosionSound_Shrapnel in the weaponry_support
    bundle): radius, PointsDamageMax, and DamageCurve (damage fraction over distance in meters)"""
    import os
    import UnityPy
    from . import h1script as H
    path = os.path.join(install, "h3vr_Data", "StreamingAssets", "assets_resources_objectids_weaponry_support")
    if not os.path.isfile(path):
        return None
    env = UnityPy.load(path)
    files = {}
    for f in env.files.values():
        for sub in getattr(f, "files", {}).values():
            if hasattr(sub, "objects"):
                files[sub.name.replace("\\", "/").split("/")[-1]] = sub
    for name in files:
        lv = S.Level(files, name)
        for g in lv.gos:
            if lv.gos[g]["m_Name"] != "FragGrenadeExplosionSound_Shrapnel":
                continue
            for cls, mb in lv.scripts(g):
                if cls == "Explosion":
                    d = H.explosion(S.Level.mb_fields(mb))
                    log(f"  H3VR frag explosion: radius {d['ExplosionRadius']} m, PointsDamageMax {d['PointsDamageMax']}")
                    return dict(name="FragGrenadeExplosionSound_Shrapnel", radius=_r(d["ExplosionRadius"]), max=_r(d["PointsDamageMax"]),
                                curve=[[_r(x) for x in k] for k in d["DamageCurve"]], usesBlockers=d["UsesBlockers"],
                                shrapnel=d["ShrapnelAmount"], shrapnelSpeed=[_r(x) for x in d["ShrapnelVelocityRange"]],
                                outdoorFactor=0.5)
    return None

"""Readers for H3VR script fields that have no type trees (raw MonoBehaviour bytes, Unity's serialization order).

Field orders are those of H3VR's own classes (Assembly-CSharp, FistVR namespace) in the player's install:
  UberShatterable, UberShatterableDamageConfig, UberShatterablePassOn, AudioEvent, SodaCan (its own fields, which
  follow FVRPhysicalObject's), Destructobin.
Each reader checks that it consumed the object's bytes exactly; on a mismatch it raises ValueError (the extractor
then reports that the H3VR build differs from the one these layouts were taken from)."""
import struct


class R:
    def __init__(self, raw, o=0):
        self.b, self.o = raw, o

    def align(self):
        self.o += (-self.o) % 4

    def i(self):
        v = struct.unpack_from("<i", self.b, self.o)[0]
        self.o += 4
        return v

    def f(self, n=1):
        v = struct.unpack_from("<%df" % n, self.b, self.o)
        self.o += 4 * n
        return v[0] if n == 1 else list(v)

    def bool(self):
        v = self.b[self.o] != 0
        self.o += 1
        self.align()
        return v

    def pptr(self):
        fid, pid = struct.unpack_from("<iq", self.b, self.o)
        self.o += 12
        return (fid, pid)

    def count(self):
        n = self.i()
        if not 0 <= n < 10000:
            raise ValueError("bad list length %d at %d" % (n, self.o - 4))
        return n

    def plist(self):
        return [self.pptr() for _ in range(self.count())]

    def ilist(self):
        return [self.i() for _ in range(self.count())]

    def string(self):
        n = self.count()
        v = self.b[self.o:self.o + n].decode("utf-8", "replace")
        self.o += n
        self.align()
        return v

    def end(self, what):
        if self.o != len(self.b):
            raise ValueError("%s: read %d of %d bytes" % (what, self.o, len(self.b)))


def audio_event(r):
    return dict(clips=r.plist(), volume=r.f(2), pitch=r.f(2), length=r.f(2))


def uber_shatterable(fields):
    """fields: the MonoBehaviour's bytes after m_Name"""
    r = R(fields)
    d = {}
    d["UsesDisplayHandles"] = r.bool()
    d["Core"] = r.pptr()
    d["RB"] = r.pptr()
    d["C"] = r.pptr()
    d["DoesColliderDisableOnBreak"] = r.bool()
    d["O"] = r.pptr()
    d["Integrity"] = r.f()
    d["DamConfig"] = r.pptr()
    d["DamageMults_PMEC"] = r.f(4)
    d["DamagePreMultCutoffs_PMEC"] = r.f(4)
    d["MeleeDamageMults_BPC"] = r.f(3)
    d["Shards"] = r.plist()
    d["SpawnOnShatter"] = r.plist()
    d["SpawnOnShatterPoints"] = r.plist()
    d["UsesSpawnOnShatterRotationType"] = r.bool()
    d["SpawnOnShatterRotTypes"] = r.ilist()
    d["ApplyForce"] = r.bool()
    d["ApplyDirectionalForce"] = r.bool()
    d["ApplyNoisedForce"] = r.bool()
    d["NoiseForceMag"] = r.f(2)
    d["Joints"] = r.plist()
    d["Shatterables"] = r.plist()
    d["MeleeDamagePassThroughRange"] = r.f(2)
    d["AudEvent_Shatter"] = audio_event(r)
    d["EnableOnDie"] = r.pptr()
    d["ReparentMeOnDestroy"] = [(r.pptr(), r.i()) for _ in range(r.count())]
    d["SetToNonKinematicOnDestroy"] = r.plist()
    d["UsesMeshDecals"] = r.bool()
    d["Decals_C"] = r.pptr()
    d["DecalRoot"] = r.pptr()
    d["DecalPassThrough"] = r.plist()
    d["JointedToEditor"] = r.plist()
    r.end("UberShatterable")
    return d


def damage_config(fields):
    r = R(fields)
    d = dict(Integrity=r.f(2), DamageMults_PMEC=r.f(4), DamagePreMultCutoffs_PMEC=r.f(4), MeleeDamageMults_BPC=r.f(3))
    r.end("UberShatterableDamageConfig")
    return d


def pass_on(fields):
    r = R(fields)
    d = dict(Shat=r.pptr())
    r.end("UberShatterablePassOn")
    return d


def soda_can_tail(fields):
    """SodaCan's own serialized fields are the last ones of the object (after FVRPhysicalObject's): Pmaterial,
    SprayPSystemPrefab, RupturePSystemPrefab, ExplosionPSystemPrefab, 8 display objects, MaxSodaForce, MaxSprayForce"""
    n = 12 * 12 + 8
    if len(fields) < n:
        raise ValueError("SodaCan: too short")
    r = R(fields, len(fields) - n)
    names = ["Pmaterial", "SprayPSystemPrefab", "RupturePSystemPrefab", "ExplosionPSystemPrefab", "Can_Undamaged",
             "Can_Crumpled", "Can_RupturedTop", "Can_RupturedBottom", "Can_RupturedSideTop", "Can_RupturedSideBottom",
             "Can_RupturedSideGlance", "Can_RupturedSideCenter"]
    d = {k: r.pptr() for k in names}
    d["MaxSodaForce"] = r.f()
    d["MaxSprayForce"] = r.f()
    r.end("SodaCan")
    return d


def reactive_steel(fields):
    """FistVR.ReactiveSteelTarget: HitEvent, HitSoundRefire, BulletHolePrefabs, PoolType, AddForceJuice,
    MaxForceImpulse, MaxHoles, HE_SteelPop"""
    r = R(fields)
    d = dict(HitEvent=audio_event(r), HitSoundRefire=r.f(), BulletHolePrefabs=r.plist(), PoolType=r.i(),
             AddForceJuice=r.bool(), MaxForceImpulse=r.f(), MaxHoles=r.i(), HE_SteelPop=r.pptr())
    r.end("ReactiveSteelTarget")
    return d


def anim_curve(r):
    """a serialized AnimationCurve (H3VR's Unity: keyframes of time, value, in slope, out slope)"""
    keys = []
    for _ in range(r.count()):
        keys.append(r.f(4))
    pre, post, rot = r.i(), r.i(), r.i()
    return keys


def explosion(fields):
    """FistVR.Explosion: radius, force, masks, damage curve and maximum (up to PointsDamageMax; the rest is not needed)"""
    r = R(fields)
    d = dict(MaxChecksPerFrame=r.i(), ExplosionRadius=r.f(), ExplosiveForce=r.f(), UsesExplosiveForceOverride=r.bool(),
             DirOverride=r.pptr(), Mask_Explosion=r.i(), Mask_Blockers=r.i(), UsesBlockers=r.bool(), HasSecondaries=r.bool(),
             SecondaryPrefab=r.pptr(), NumSecondaries=r.i(), SecondaryVelocity=r.f(), LegacyUpForce=r.f(), ShrapnelPrefab=r.pptr(),
             ShrapnelAmount=r.i(), ShrapnelPerFrame=r.i(), ShrapnelVelocityRange=r.f(2), DoesRadiusDamage=r.bool())
    d["DamageCurve"] = anim_curve(r)
    d["PointsDamageMax"] = r.f()
    return d

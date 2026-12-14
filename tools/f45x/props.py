"""H3VR's default vault scenes for Friendly 45 (spawned by H3VR at level start): props rebuilt from the prefabs in the
player's own H3VR install (assets_resources_objectids_toytargetstools), placed where the vault file has them.

Each prop becomes one body (dynamic or kinematic) with renderers and colliders in its space. Breakable props (H3VR's
UberShatterable: clay pots, clay pigeons) also get their first-level shards as inactive bodies that the plugin swaps in
when a bullet hits; the wooden standees are kinematic and fall over when hit (H3VR's SteelPopTarget)."""
import os

import UnityPy

from . import meshes as MS
from . import scene as S
from . import umath
from . import vault as V

BUNDLE = "assets_resources_objectids_toytargetstools"
# vault ObjectID -> (prefab in the bundle, behavior). behavior: dynamic | static | shatter | release
PROPS = {
    "ClayPotLarge": ("ClayFlowerPot_Large", "shatter"),
    "ClayPotSmall": ("ClayFlowerPot_Small", "shatter"),
    "ClayPigeonSmall": ("ClayPigeon_Regulation", "shatter"),
    "ClayPigeonLarge": ("ClayPigeon_Oversized", "shatter"),
    "SodaCanSarge": ("SodaCan", "dynamic"),
    "SteelPlateGong": ("SteelPlate_Gong", "dynamic"),
    "SteelPlate10InchRound": ("SteelPlate_10InchRound", "dynamic"),
    "WoodStandeeSoldierRight": ("WoodStandee_HotDogSolider_Right", "release"),
    "SteelRodWithPlinth": ("SteelRodWithPlinth", "static"),
    "_FoldingTable": ("PlaceableFoldingTable", "static"),
    "Destructobin": ("DestructobinPlaceable", "static"),
    "ThingFlinger": ("Thingflinger", "static"),
}
VAULTS = (("sharedassets11.assets", 332, 1), ("sharedassets39.assets", 5, 2))     # day, night (mask bits)


def r6(v):
    return [round(float(x), 6) for x in v]


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def look_rotation(fwd, up):
    """3x3 rotation columns (right, up, forward) like Unity's Quaternion.LookRotation"""
    f = umath.normalize(fwd)
    r = umath.normalize(_cross(up, f))
    u = _cross(f, r)
    return r, u, f


def trs_from_vault(pos, fwd, up, scale):
    r, u, f = look_rotation(fwd, up)
    return [r[0] * scale[0], u[0] * scale[1], f[0] * scale[2], pos[0],
            r[1] * scale[0], u[1] * scale[1], f[1] * scale[2], pos[1],
            r[2] * scale[0], u[2] * scale[1], f[2] * scale[2], pos[2],
            0.0, 0.0, 0.0, 1.0]


def load_vaults(install, log):
    """[(mask, [elements])] read from the scene files' VaultFileWrapper objects"""
    out = []
    data = os.path.join(install, "h3vr_Data")
    for fn, pid, mask in VAULTS:
        env = UnityPy.load(os.path.join(data, fn))
        sf = list(env.files.values())[0]
        o = sf.objects.get(pid)
        if o is None:
            log(f"  vault object {fn}:{pid} not found")
            continue
        out.append((mask, V.parse(o.get_raw_data())))
    return out


def open_bundle(install):
    env = UnityPy.load(os.path.join(install, "h3vr_Data", "StreamingAssets", BUNDLE))
    files = {}
    for f in env.files.values():
        for sub in getattr(f, "files", {}).values():
            if hasattr(sub, "objects"):
                files[sub.name.replace("\\", "/").split("/")[-1]] = sub
    name = next(iter(files))
    return env, S.Level(files, name)


def _subtree(lv, g, include_root_inactive=False):
    """active descendants of g (an inactive child ends its branch); g itself is included"""
    out = [g]
    stack = list(lv.children(g))
    while stack:
        c = stack.pop()
        if not lv.gos[c].get("m_IsActive", 1):
            continue
        out.append(c)
        stack.extend(lv.children(c))
    return out


def _rb(lv, g):
    rb = lv.component(g, "Rigidbody")
    return rb.read_typetree() if rb is not None else None


def extract_props(ex, install, log):
    """adds bodies/renderers/colliders for every vault prop; returns (props summary list, items list, skipped)"""
    vaults = load_vaults(install, log)
    env, plv = open_bundle(install)
    roots = {plv.gos[plv.go_of_tr(t)]["m_Name"]: plv.go_of_tr(t) for t, tt in plv.trs.items()
             if tt["m_Father"]["m_PathID"] == 0}
    props, items, skipped = [], [], {}
    from . import breakables as B
    from . import flinger as FL
    bk = B.Breakables(ex, plv)
    shatter_entries, soda_entries, bin_entries, steel_entries = [], [], [], []
    names, flinger = {}, None          # prefab -> (H3VR DisplayName, ItemID); the clay thrower's description
    for mask, els in vaults:
        n = 0
        for e in els:
            spec = PROPS.get(e["id"]) if e["type"] == "object" else None
            if spec is None:
                items.append(dict(id=e["id"], type=e["type"], pos=e["pos"], forward=e["forward"], up=e["up"], mask=mask,
                                  rounds=e.get("rounds") or [], chambers=e.get("chambers") or []))
                continue
            prefab, behavior = spec
            root = roots.get(prefab)
            if root is None:
                skipped[e["id"]] = "prefab %s not in %s" % (prefab, BUNDLE)
                continue
            n += 1
            inst = "Vault%s/%02d %s" % ("Day" if mask == 1 else "Night", n, e["id"])
            _, _, rs = umath.decompose(plv.world_of_go(root))
            M = trs_from_vault(e["pos"], e["forward"], e["up"], rs)
            Rinv = umath.inverse(plv.world_of_go(root))

            def world(g):
                return umath.mul(M, umath.mul(Rinv, plv.world_of_go(g)))

            rbt = _rb(plv, root) or dict(m_Mass=1.0, m_Drag=0.0, m_AngularDrag=0.05, m_UseGravity=1, m_Constraints=0)
            # H3VR's vault flags decide (FVRPhysicalObject.IsKinematicLocked / IsPickupLocked, stored per element):
            # the gong, rods, tables, bin, and standees are kinematic-locked; pots, cans, pigeons, the 10-inch plate, and
            # the clay thrower are loose physics objects
            fl = e.get("flags") or {}
            if "IsKinematicLocked" in fl:
                dynamic = fl["IsKinematicLocked"] != "True"
            else:
                dynamic = behavior in ("dynamic", "shatter")
            if not dynamic and behavior == "release":
                behavior = "static"            # H3VR's standees are kinematic-locked: they do not fall
            body = _body(inst, e["id"], M, rbt, mask, kinematic=not dynamic, on_hit=None)
            # H3VR (FVRPhysicalObject.IsInteractable / IsDistantGrabbable): only IsPickupLocked forbids grabbing; a
            # kinematic-locked object can be grabbed (BeginInteraction makes its body dynamic while held) and stays
            # where it is let go (EndInteraction makes it kinematic again)
            body["pickup"] = fl.get("IsPickupLocked", "False") != "True"
            body["kinematicLocked"] = not dynamic
            ex.bodies.append(body)
            ex.body_by_path[inst] = body
            extra = []
            soda = None
            if e["id"] == "SodaCanSarge":
                soda, extra = _soda(bk, plv, root, inst)
            _content(ex, plv, _subtree(plv, root) + extra, world, M, inst, mask, convex=dynamic or behavior == "release",
                     hint=prefab, root=root, hidden=set(extra))
            shards = []
            entries = _shatter_tree(ex, bk, plv, root, inst, world, mask, prefab)
            base = len(shatter_entries)
            for en in entries:
                shards.extend(en["shards"])
                en["index"] += base                                     # indices into the whole list
                en["passthrough"] = [base + i for i in en["passthrough"]]
            shatter_entries.extend(entries)
            if soda is not None:
                soda_entries.append(soda)
            bin_entries.extend(_bins(plv, root, inst, world, M))
            for cls, mb in plv.scripts(root):
                if cls == "ReactiveSteelTarget":
                    steel_entries.append(B.steel_entry(bk, plv, root, mb, inst))
            body["shards"] = shards
            if prefab not in names:
                names[prefab] = FL.display_name(plv, root)
            if e["id"] == "ThingFlinger" and flinger is None:
                flinger = FL.extract(ex, bk, plv, root, log) or False
            props.append(dict(id=e["id"], prefab=prefab, behavior=behavior, path=inst, mask=mask, pos=e["pos"],
                              shards=len(shards), kinematic=not dynamic, pickup=body["pickup"], flags=fl,
                              displayName=names[prefab][0] or e["id"], itemId=names[prefab][1] or e["id"]))
        log(f"  vault mask {mask}: {n} props")
    ex.breakables = dict(shatter=shatter_entries, soda=soda_entries, fx=bk.fx, sfx=bk.sfx, bins=bin_entries, steel=steel_entries,
                         flinger=flinger or None)
    ex.bk = bk
    ex.fx_tex_users = bk.fx_tex
    log(f"  breakables: {len(shatter_entries)} shatterable parts, {len(soda_entries)} soda cans, {len(bk.fx)} particle effects, {len(bk.sfx)} sounds")
    del env
    return props, items, skipped


def _body(path, name, M, rbt, mask, kinematic, on_hit):
    p, q, s = umath.decompose(M)
    return dict(id=-1, path=path, name=name, pos=r6(p), rot=r6(q), scale=r6(s), mass=round(rbt.get("m_Mass", 1.0), 5),
                drag=round(rbt.get("m_Drag", 0.0), 5), angularDrag=round(rbt.get("m_AngularDrag", 0.05), 5),
                gravity=bool(rbt.get("m_UseGravity", 1)), interpolate=1, constraints=rbt.get("m_Constraints", 0),
                collision=1, layer=0, joints=[], mask=mask, kinematic=bool(kinematic), onHit=on_hit, prop=True)


def _content(ex, lv, gos, world, B, body_path, mask, convex, hint, root=None, hidden=()):
    """renderers and colliders of the given prefab objects, in the space of body matrix B; each carries its node (the
    object's path in the prefab), so the plugin can switch H3VR's Core objects off and on; `hidden` objects (the soda
    can's other states) are built switched off"""
    from . import breakables as BR
    Binv = umath.inverse(B)
    for g in gos:
        node = BR.rel_path(lv, root, g) if root is not None else lv.gos[g]["m_Name"]
        rel = umath.mul(Binv, world(g))
        mr = lv.component(g, "MeshRenderer")
        mf = lv.component(g, "MeshFilter")
        if mr is not None and mf is not None:
            t = mr.read_typetree()
            mo = lv.res(mf.read_typetree()["m_Mesh"])
            if t["m_Enabled"] and mo is not None:
                md = MS.extract(ex.mcache, mo, matrix=rel)
                if md.vcount:
                    if not md.nrm:
                        MS.fix_normals(md)
                    mats = []
                    for m in t["m_Materials"][:max(1, len(md.subs))]:
                        mo2 = lv.res(m)
                        mats.append(ex.material_for(lv, mo2) if mo2 is not None else -1)
                    mid = ex.store_mesh(md)
                    ex.renderers.append(dict(id=len(ex.renderers), name=lv.gos[g]["m_Name"], path=body_path + "/" + lv.gos[g]["m_Name"],
                                             mesh=mid, mats=mats, layer=0, mask=mask, tris=md.tris, space="body",
                                             body=None, lod=None, static_batched=False, body_path=body_path,
                                             node=node, hidden=g in hidden))
        for c in lv.components(g):
            tn = c.type.name
            if tn not in ("BoxCollider", "SphereCollider", "CapsuleCollider", "MeshCollider"):
                continue
            ct = c.read_typetree()
            if not ct["m_Enabled"] or ct.get("m_IsTrigger"):
                continue
            ex.add_collider(lv, tn, ct, g, body_path + "/" + lv.gos[g]["m_Name"], rel, body_path, mask,
                            force_convex=convex, surface_hint=hint + "/" + lv.gos[g]["m_Name"])
            ex.colliders[-1]["node"] = node


def _soda(bk, lv, root, inst):
    """H3VR's SodaCan: its display objects (one per state; all but the undamaged can are off in the prefab) and effects"""
    from . import breakables as BR
    from . import h1script as H
    for cls, mb in lv.scripts(root):
        if cls != "SodaCan":
            continue
        d = H.soda_can_tail(S.Level.mb_fields(mb))
        sf = mb.assets_file
        nodes, extra = {}, []
        for k in ("Can_Undamaged", "Can_Crumpled", "Can_RupturedTop", "Can_RupturedBottom", "Can_RupturedSideTop",
                  "Can_RupturedSideBottom", "Can_RupturedSideGlance", "Can_RupturedSideCenter"):
            g = BR.go_of(lv, sf, d[k])
            nodes[k] = BR.rel_path(lv, root, g) if g else None
            if g and not lv.gos[g].get("m_IsActive", 1):
                extra.append(g)
        fx = {}
        for k in ("SprayPSystemPrefab", "RupturePSystemPrefab", "ExplosionPSystemPrefab"):
            g = BR.go_of(lv, sf, d[k])
            fx[k] = bk.fx_prefab(g) if g else -1
        return dict(body=inst, nodes=nodes, spray=fx["SprayPSystemPrefab"], rupture=fx["RupturePSystemPrefab"],
                    explosion=fx["ExplosionPSystemPrefab"], maxSodaForce=round(d["MaxSodaForce"], 5),
                    maxSprayForce=round(d["MaxSprayForce"], 5)), extra
    return None, []


def _shatter_tree(ex, bk, lv, root, inst, world, mask, prefab):
    """every UberShatterable in the prefab (active or not): its parameters, and its shards as switched-off bodies"""
    from . import breakables as BR
    from . import h1script as H

    def walk(g):
        yield g
        for c in lv.children(g):
            yield from walk(c)

    found = []
    for g in walk(root):
        for cls, mb in lv.scripts(g):
            if cls == "UberShatterable":
                found.append((g, mb, H.uber_shatterable(S.Level.mb_fields(mb))))
    if not found:
        return []
    # bodies: the prop's own and one per shard rigidbody (built switched off; H3VR keeps them inactive in the prefab)
    body_of_go = {root: inst}
    for g, mb, d in found:
        for pp in d["Shards"]:
            sg = BR.go_of(lv, mb.assets_file, pp)
            if sg is not None and sg not in body_of_go:
                body_of_go[sg] = inst + "/" + BR.rel_path(lv, root, sg)

    def owner(g):
        for a in lv.ancestors(g):
            if a in body_of_go:
                return a
        return root

    for sg, sp in body_of_go.items():
        if sg == root:
            continue
        Ms = world(sg)
        sb = _body(sp, lv.gos[sg]["m_Name"], Ms, _rb(lv, sg) or dict(m_Mass=0.1), mask, kinematic=False, on_hit=None)
        ptr = lv.parent_tr(lv.go2tr[sg])
        sb["shardOf"] = body_of_go[owner(lv.go_of_tr(ptr) if ptr else root)]
        sb["pickup"] = False
        ex.bodies.append(sb)
        ex.body_by_path[sp] = sb
        _content(ex, lv, _subtree(lv, sg), world, Ms, sp, mask, convex=True, hint=prefab, root=root)
    index = {g: i for i, (g, _, _) in enumerate(found)}
    entries = []
    for g, mb, d in found:
        sf = mb.assets_file
        node = BR.rel_path(lv, root, g)

        def nodep(pp):
            x = BR.go_of(lv, sf, pp)
            return BR.rel_path(lv, root, x) if x is not None else None

        own = owner(g)
        rb_go = BR.go_of(lv, sf, d["RB"])
        dc = None
        if d["DamConfig"][1]:
            o = lv.res({"m_FileID": d["DamConfig"][0], "m_PathID": d["DamConfig"][1]}, sf)
            if o is not None:
                dc = H.damage_config(S.Level.mb_fields(o))
        own_inv = umath.inverse(world(own))

        def pose(x):
            p_, q_, _ = umath.decompose(umath.mul(own_inv, world(x)))
            return [round(v, 5) for v in p_] + [round(v, 6) for v in q_]

        spawn = []
        for i, pp in enumerate(d["SpawnOnShatter"]):
            fg = BR.go_of(lv, sf, pp)
            if fg is None:
                continue
            pg = BR.go_of(lv, sf, d["SpawnOnShatterPoints"][i]) if i < len(d["SpawnOnShatterPoints"]) else g
            pg = pg if pg is not None else g
            rt = d["SpawnOnShatterRotTypes"][i] if d["UsesSpawnOnShatterRotationType"] and i < len(d["SpawnOnShatterRotTypes"]) else 0
            spawn.append(dict(fx=bk.fx_prefab(fg), point=BR.rel_path(lv, root, pg), rot=rt, pose=pose(pg)))
        pas = []
        for pp in d["Shatterables"]:
            o = lv.file_of(sf, pp[0]).objects.get(pp[1]) if pp[1] else None
            if o is not None:
                tg = struct_go(o)
                if tg in index:
                    pas.append(index[tg])
        e = dict(index=len(entries), body=body_of_go[own], node=node, pose=pose(g), core=nodep(d["Core"]), collider=nodep(d["C"]),
                 ownsBody=rb_go is not None and body_of_go.get(rb_go) == body_of_go[own],
                 integrity=[round(d["Integrity"], 4)] * 2 if dc is None else [round(x, 4) for x in dc["Integrity"]],
                 mults=[round(x, 4) for x in (dc or d)["DamageMults_PMEC"]],
                 cutoffs=[round(x, 4) for x in (dc or d)["DamagePreMultCutoffs_PMEC"]],
                 melee=[round(x, 4) for x in (dc or d)["MeleeDamageMults_BPC"]],
                 colliderDisable=d["DoesColliderDisableOnBreak"], applyForce=d["ApplyForce"],
                 applyDirectional=d["ApplyDirectionalForce"], applyNoised=d["ApplyNoisedForce"],
                 noise=[round(x, 4) for x in d["NoiseForceMag"]],
                 shards=[body_of_go[x] for x in (BR.go_of(lv, sf, pp) for pp in d["Shards"]) if x in body_of_go],
                 passthrough=pas, spawn=spawn, audio=bk.audio_event(d["AudEvent_Shatter"], sf),
                 enableOnDie=nodep(d["EnableOnDie"]),
                 nonKinematic=[body_of_go[x] for x in (BR.go_of(lv, sf, pp) for pp in d["SetToNonKinematicOnDestroy"]) if x in body_of_go],
                 meleePassRange=[round(x, 4) for x in d["MeleeDamagePassThroughRange"]],
                 joints=len(d["Joints"]), reparent=len(d["ReparentMeOnDestroy"]), decals=d["UsesMeshDecals"],
                 hasObject=bool(d["O"][1]))
        entries.append(e)
    return entries


def struct_go(o):
    import struct
    return struct.unpack_from("<iq", o.get_raw_data(), 0)[1]


def _bins(lv, root, inst, world, B):
    """H3VR's Destructobin trigger boxes (FistVR.Destructobin on a trigger BoxCollider), in the body's space"""
    out = []
    Binv = umath.inverse(B)

    def walk(g):
        yield g
        for c in lv.children(g):
            yield from walk(c)

    for g in walk(root):
        if not any(cls == "Destructobin" for cls, _ in lv.scripts(g)):
            continue
        bc = lv.component(g, "BoxCollider")
        if bc is None:
            continue
        t = bc.read_typetree()
        p, q, sc = umath.decompose(umath.mul(Binv, world(g)))
        out.append(dict(body=inst, node=lv.gos[g]["m_Name"], trigger=bool(t.get("m_IsTrigger")), enabled=bool(t["m_Enabled"]),
                        pos=[round(v, 5) for v in p], rot=[round(v, 6) for v in q], scale=[round(v, 5) for v in sc],
                        center=[round(t["m_Center"][k], 5) for k in "xyz"], size=[round(t["m_Size"][k], 5) for k in "xyz"]))
    return out


def scene_steel(ex, levels, log):
    """ReactiveSteelTarget on the scenes' own steel (hanging plates, stand plates and hangers): one entry per body"""
    bk = getattr(ex, "bk", None)
    if bk is None or not hasattr(ex, "breakables"):
        return
    seen = {e["body"] for e in ex.breakables["steel"]}
    n = 0
    for lv in levels:
        for g in lv.gos:
            for cls, mb in lv.scripts(g):
                if cls != "ReactiveSteelTarget":
                    continue
                body = None
                for a in lv.ancestors(g):
                    p = lv.path(a)
                    if p in ex.body_by_path:
                        body = p
                        break
                if body is None or body in seen:
                    continue
                seen.add(body)
                ex.breakables["steel"].append(steel_entry_scene(bk, lv, g, mb, body))
                n += 1
    log(f"  steel targets with H3VR's hit sound: {len(ex.breakables['steel'])} ({n} in the scenes)")


def steel_entry_scene(bk, lv, g, mb, body):
    from . import breakables as B
    return B.steel_entry(bk, lv, g, mb, body)

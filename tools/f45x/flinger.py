"""H3VR's clay thrower (FistVR.ThingFlinger on the Thingflinger prefab in assets_resources_objectids_toytargetstools):
everything the plugin needs to rebuild it, read from the player's own install (the bundle keeps type trees, so the
script's fields, the panel's RectTransforms, Images, Texts, Buttons with their persistent calls, H3VR's pointable
buttons, and its button sets are read as Unity serialized them).

Output (scene.json breakables.flinger):
  barrel / muzzle / scan / panelSound   poses (x y z qx qy qz qw) relative to the thrower's body (muzzle: to the barrel);
                                        scan also has H3VR's half extents (ScanningBed.localScale * 0.5) and layer mask
  fire, beeps                           H3VR's AudioEvents (clips in sfx/, volume, pitch) and the pools SM plays them through
  canvas                                the panel canvas: pose and scale in the body, size, CanvasScaler values
  nodes                                 the panel's objects in H3VR's order (parent first, siblings in order): RectTransform,
                                        active state, Image, Text, Button calls, FVRPointableButton colors, button sets
  sprites                               the sprites the Images use (texture id, rect, border, pivot, pixels per unit)
  fonts                                 the fonts the Texts use, written as ui/<name>.ttf (H3VR's own font data)
  fields                                ThingFlinger's references (OBS_* button sets, BTN_* buttons, LBL_ScannedObject,
                                        Settings) as node indices
  values                                each button set's values, from its buttons' own labels ("Infinite" = 0), in order
The rules (timing, spread, cleanup) are H3VR's ThingFlinger code, re-implemented in the plugin (src/Flinger.cs)."""
import re

from . import h1script as H
from . import umath

POSE_ROUND = 6


def _pose(m):
    p, q, s = umath.decompose(m)
    return [round(v, POSE_ROUND) for v in p] + [round(v, POSE_ROUND) for v in q], [round(v, POSE_ROUND) for v in s]


def _col(c):
    return [round(c["r"], 4), round(c["g"], 4), round(c["b"], 4), round(c["a"], 4)]


def _v2(v):
    return [round(v["x"], 4), round(v["y"], 4)]


def _number(label):
    """a button set label as H3VR's value: '15' -> 15, '0.1' -> 0.1, 'Infinite' -> 0 (the program length table)"""
    t = label.strip()
    if t.lower() == "infinite":
        return 0.0
    m = re.match(r"^-?\d+(\.\d+)?", t)
    return float(m.group(0)) if m else None


def _audio(bk, ev, sf, lv):
    return bk.audio_event(dict(clips=[(c["m_FileID"], c["m_PathID"]) for c in ev["Clips"]],
                               volume=[ev["VolumeRange"]["x"], ev["VolumeRange"]["y"]],
                               pitch=[ev["PitchRange"]["x"], ev["PitchRange"]["y"]]), sf, lv)


def extract(ex, bk, lv, root, log):
    """the thrower's description, or None (with a warning) when the prefab is not as expected"""
    mb = next((o for cls, o in lv.scripts(root) if cls == "ThingFlinger"), None)
    if mb is None:
        ex.warn("Thingflinger: no ThingFlinger script on the prefab; the clay thrower stays a plain prop")
        return None
    t = mb.read_typetree()
    need = ("Barrel", "Muzzle", "ScanningBed", "PanelSoundOrig", "OBS_LaunchElevation", "OBS_LaunchVelocity",
            "OBS_LaunchSpread", "OBS_AutoDelete", "OBS_ProgramLength", "OBS_WaveSize", "OBS_TimeBetweenWaves",
            "BTN_StartNow", "BTN_Start", "BTN_Stop", "BTN_ClearTargets", "LBL_ScannedObject", "Settings",
            "AudEvent_Fire", "AudEvents_Beep", "LM_Scan")
    missing = [k for k in need if k not in t]
    if missing:
        ex.warn("Thingflinger: script fields missing (%s); the clay thrower stays a plain prop" % ", ".join(missing))
        return None
    sf = mb.assets_file
    rinv = umath.inverse(lv.world_of_go(root))

    def go_of_tr_pp(pp):
        tp = pp["m_PathID"]
        return lv.go_of_tr(tp) if tp in lv.trs else None

    def rel(g):
        return umath.mul(rinv, lv.world_of_go(g))

    barrel = go_of_tr_pp(t["Barrel"])
    muzzle = go_of_tr_pp(t["Muzzle"])
    bed = go_of_tr_pp(t["ScanningBed"])
    snd = go_of_tr_pp(t["PanelSoundOrig"])
    if None in (barrel, muzzle, bed, snd):
        ex.warn("Thingflinger: a transform reference does not resolve; the clay thrower stays a plain prop")
        return None
    from . import breakables as BR
    bpose, _ = _pose(rel(barrel))
    mpose, _ = _pose(umath.mul(umath.inverse(lv.world_of_go(barrel)), lv.world_of_go(muzzle)))
    spose, _ = _pose(rel(bed))
    bt = lv.trs[lv.go2tr[bed]]
    half = [round(bt["m_LocalScale"][k] * 0.5, 6) for k in "xyz"]
    ppose, _ = _pose(rel(snd))
    out = dict(prefab=lv.gos[root]["m_Name"],
               barrel=dict(node=BR.rel_path(lv, root, barrel), pose=bpose),
               muzzle=dict(node=BR.rel_path(lv, root, muzzle), pose=mpose),
               scan=dict(node=BR.rel_path(lv, root, bed), pose=spose, halfExtents=half, layers=t["LM_Scan"]["m_Bits"]),
               panelSound=dict(node=BR.rel_path(lv, root, snd), pose=ppose),
               fire=_audio(bk, t["AudEvent_Fire"], sf, lv), firePool="Generic",
               beeps=[_audio(bk, e, sf, lv) for e in t["AudEvents_Beep"]], beepPool="GenericClose")
    # ---- the panel
    canvas = None
    for g in _walk(lv, root):
        if lv.component(g, "Canvas") is not None:
            canvas = g
            break
    if canvas is None:
        ex.warn("Thingflinger: no Canvas in the prefab; the clay thrower has no panel")
        return None
    ct = lv.component(canvas, "Canvas").read_typetree()
    cpose, cscale = _pose(rel(canvas))
    crt = lv.trs[lv.go2tr[canvas]]
    scaler = next((o.read_typetree() for c, o in lv.scripts(canvas) if c == "CanvasScaler"), {})
    out["canvas"] = dict(node=BR.rel_path(lv, root, canvas), pose=cpose, scale=cscale, size=_v2(crt["m_SizeDelta"]),
                         pivot=_v2(crt["m_Pivot"]), renderMode=ct["m_RenderMode"],
                         referencePixelsPerUnit=round(scaler.get("m_ReferencePixelsPerUnit", 100.0), 4),
                         dynamicPixelsPerUnit=round(scaler.get("m_DynamicPixelsPerUnit", 1.0), 4))
    nodes, node_of_go, node_of_mb = [], {}, {}
    sprites, sprite_index, fonts, font_index = [], {}, [], {}

    def sprite(pp):
        pid = pp["m_PathID"]
        if not pid:
            return -1
        if pid in sprite_index:
            return sprite_index[pid]
        o = lv.res(pp, sf)
        if o is None:
            return -1
        st = o.read_typetree()
        tex = lv.res(st["m_RD"]["texture"], o.assets_file)
        tid = ex.reg.add_object(tex, linear=False) if tex is not None else -1
        if tid < 0:
            return -1
        r, b = st["m_Rect"], st["m_Border"]
        sprite_index[pid] = len(sprites)
        sp = dict(name=st["m_Name"], texture=tid, rect=[round(r[k], 4) for k in ("x", "y", "width", "height")],
                  border=[round(b[k], 4) for k in ("x", "y", "z", "w")], pivot=_v2(st["m_Pivot"]),
                  ppu=round(st["m_PixelsToUnits"], 4))
        sprites.append(sp)
        ex.ui_tex_users.append(sp)          # kept when unused textures are pruned (its "texture" is renumbered)
        return sprite_index[pid]

    def font(pp):
        pid = pp["m_PathID"]
        if pid in font_index:
            return font_index[pid]
        o = lv.res(pp, sf)
        if o is None:
            return -1
        ft = o.read_typetree()
        data = bytes(ft.get("m_FontData") or b"")
        if not data:
            return -1
        name = re.sub(r"[^A-Za-z0-9_.-]", "_", ft["m_Name"])
        fname = "ui/%s.ttf" % name
        ex.write_bytes(fname, data)
        font_index[pid] = len(fonts)
        fonts.append(dict(name=ft["m_Name"], file=fname, family=(ft.get("m_FontNames") or [""])[0], bytes=len(data)))
        return font_index[pid]

    def visit(g, parent):
        idx = len(nodes)
        node_of_go[g] = idx
        rt = lv.trs[lv.go2tr[g]]
        lp, lr, ls = rt["m_LocalPosition"], rt["m_LocalRotation"], rt["m_LocalScale"]
        n = dict(name=lv.gos[g]["m_Name"], parent=parent, active=bool(lv.gos[g]["m_IsActive"]), layer=lv.gos[g]["m_Layer"],
                 anchorMin=_v2(rt.get("m_AnchorMin", {"x": 0.5, "y": 0.5})), anchorMax=_v2(rt.get("m_AnchorMax", {"x": 0.5, "y": 0.5})),
                 anchoredPosition=_v2(rt.get("m_AnchoredPosition", {"x": lp["x"], "y": lp["y"]})),
                 sizeDelta=_v2(rt.get("m_SizeDelta", {"x": 100.0, "y": 100.0})), pivot=_v2(rt.get("m_Pivot", {"x": 0.5, "y": 0.5})),
                 z=round(lp["z"], 4), rot=[round(lr[k], 6) for k in "xyzw"], scale=[round(ls[k], 6) for k in "xyz"])
        nodes.append(n)
        for cls, o in lv.scripts(g):
            node_of_mb[o.path_id] = idx
            st = o.read_typetree()
            if cls == "Image":
                n["image"] = dict(sprite=sprite(st["m_Sprite"]), color=_col(st["m_Color"]), type=st["m_Type"],
                                  raycast=bool(st["m_RaycastTarget"]), preserveAspect=bool(st["m_PreserveAspect"]),
                                  fillCenter=bool(st["m_FillCenter"]), enabled=bool(st["m_Enabled"]))
            elif cls == "Text":
                fd = st["m_FontData"]
                n["text"] = dict(text=st["m_Text"], font=font(fd["m_Font"]), size=fd["m_FontSize"], style=fd["m_FontStyle"],
                                 align=fd["m_Alignment"], hOverflow=fd["m_HorizontalOverflow"], vOverflow=fd["m_VerticalOverflow"],
                                 lineSpacing=round(fd["m_LineSpacing"], 4), richText=bool(fd["m_RichText"]),
                                 color=_col(st["m_Color"]), raycast=bool(st["m_RaycastTarget"]), enabled=bool(st["m_Enabled"]))
            elif cls == "Button":
                n["button"] = dict(calls=[dict(method=c["m_MethodName"], mode=c["m_Mode"], arg=c["m_Arguments"]["m_IntArgument"],
                                               target=c["m_Target"]["m_PathID"]) for c in st["m_OnClick"]["m_PersistentCalls"]["m_Calls"]])
            elif cls == "FVRPointableButton":
                n["pointable"] = dict(unselected=_col(st["ColorUnselected"]), selected=_col(st["ColorSelected"]),
                                      image=st["Image"]["m_PathID"], text=st["Text"]["m_PathID"], range=round(st["MaxPointingRange"], 4))
            elif cls == "FVRPointable":
                n["pointTarget"] = round(st["MaxPointingRange"], 4)
            elif cls == "OptionsPanel_ButtonSet":
                n["set"] = dict(selectedColor=_col(st["SelectedColor"]), unselectedColor=_col(st["UnSelectedColor"]),
                                highlightedColor=_col(st["HighlightedColor"]), pointable=bool(st["UsesPointableButtons"]),
                                buttons=[b["m_PathID"] for b in st["ButtonsInSet"]], selected=st["selectedButton"])
        for c in lv.children(g):
            visit(c, idx)

    visit(canvas, -1)
    # MonoBehaviour references -> node indices
    flinger_pid = mb.path_id
    for n in nodes:
        if "button" in n:
            for c in n["button"]["calls"]:
                c["target"] = "flinger" if c["target"] == flinger_pid else node_of_mb.get(c["target"], -1)
        if "pointable" in n:
            n["pointable"]["image"] = node_of_mb.get(n["pointable"]["image"], -1)
            n["pointable"]["text"] = node_of_mb.get(n["pointable"]["text"], -1)
        if "set" in n:
            n["set"]["buttons"] = [node_of_mb.get(b, -1) for b in n["set"]["buttons"]]
    fields = {}
    for k in ("OBS_LaunchElevation", "OBS_LaunchVelocity", "OBS_LaunchSpread", "OBS_AutoDelete", "OBS_ProgramLength",
              "OBS_WaveSize", "OBS_TimeBetweenWaves", "LBL_ScannedObject"):
        fields[k] = node_of_mb.get(t[k]["m_PathID"], -1)
    for k in ("BTN_StartNow", "BTN_Start", "BTN_Stop", "BTN_ClearTargets", "Settings"):
        fields[k] = node_of_go.get(t[k]["m_PathID"], -1)
    out["fields"] = fields
    # each button set's values from its buttons' labels (H3VR's tables m_launchElevations etc. are what the labels say)
    values = {}
    for k in ("OBS_LaunchElevation", "OBS_LaunchVelocity", "OBS_LaunchSpread", "OBS_AutoDelete", "OBS_ProgramLength",
              "OBS_WaveSize", "OBS_TimeBetweenWaves"):
        si = fields[k]
        vals = []
        if si >= 0 and "set" in nodes[si]:
            for bi in nodes[si]["set"]["buttons"]:
                lab = nodes[bi].get("text", {}).get("text", "") if bi >= 0 else ""
                vals.append(_number(lab))
        if not vals or any(v is None for v in vals):
            ex.warn(f"Thingflinger: {k} labels do not read as numbers ({vals}); the clay thrower stays a plain prop")
            return None
        values[k[4:]] = vals
    out["values"] = values
    out["nodes"] = nodes
    out["sprites"] = sprites
    out["fonts"] = fonts
    # every reference resolved?
    bad = [k for k, v in fields.items() if v < 0]
    if bad:
        ex.warn("Thingflinger: references not found in the panel: " + ", ".join(bad))
    log(f"  clay thrower: {len(nodes)} panel objects, {sum(1 for n in nodes if 'button' in n)} buttons, {len(sprites)} sprites, "
        f"{len(fonts)} fonts; values {values}")
    return out


def _walk(lv, g):
    yield g
    for c in lv.children(g):
        yield from _walk(lv, c)


def display_name(lv, root):
    """H3VR's FVRObject.DisplayName and ItemID of a prefab (its FVRPhysicalObject's ObjectWrapper), or (None, None)"""
    for cls, mb in lv.scripts(root):
        try:
            t = mb.read_typetree()
        except Exception:
            continue
        pp = t.get("ObjectWrapper")
        if not pp or not pp.get("m_PathID"):
            continue
        o = lv.res(pp, mb.assets_file)
        if o is None:
            continue
        w = o.read_typetree()
        return w.get("DisplayName"), w.get("ItemID")
    return None, None

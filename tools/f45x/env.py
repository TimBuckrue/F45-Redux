"""Environment of each variant: RenderSettings (fog, ambient, skybox, reflection), the lights, and the sky textures.

The day sky is a 6-sided skybox (Skybox/6 Sided), a shader H3VR2 does not have; its six camera-view faces are turned
into one cubemap for H3VR2's Skybox/Cubemap. The top and bottom faces' rotations are found by matching their edges
against the side faces, and the result is checked against H3VR's own reflection capture of the same sky (EnvCapture1).
"""
import math

from PIL import Image, ImageChops, ImageStat

from . import textures as T
from . import umath


def _col(c):
    return [round(c["r"], 6), round(c["g"], 6), round(c["b"], 6), round(c["a"], 6)]


def render_settings(level):
    for o in level.O.values():
        if o.type.name == "RenderSettings":
            return o.read_typetree()
    return None


def lights(level):
    out = []
    for pid, o in level.O.items():
        if o.type.name != "Light":
            continue
        t = o.read_typetree()
        g = t["m_GameObject"]["m_PathID"]
        if not level.active(g) or not t["m_Enabled"]:
            continue
        m = level.world_of_go(g)
        p, q, s = umath.decompose(m)
        fwd = umath.normalize(umath.vector(m, (0, 0, 1)))
        out.append(dict(name=level.gos[g]["m_Name"], type=["spot", "directional", "point", "area"][t["m_Type"]] if t["m_Type"] < 4 else "?",
                        color=_col(t["m_Color"]), intensity=round(t["m_Intensity"], 5), range=round(t["m_Range"], 4),
                        spotAngle=round(t["m_SpotAngle"], 4), pos=[round(v, 5) for v in p], rot=[round(v, 6) for v in q],
                        forward=[round(v, 6) for v in fwd], shadows=t["m_Shadows"]["m_Type"],
                        cookie=bool(t["m_Cookie"]["m_PathID"]), cullingMask=t["m_CullingMask"]["m_Bits"]))
    return out


def describe(level):
    rs = render_settings(level)
    sky = level.res(rs["m_SkyboxMaterial"])
    skyd = None
    if sky is not None:
        mt = sky.read_typetree()
        sh = level.res(mt["m_Shader"], sky.assets_file)
        shn = sh.read().m_ParsedForm.m_Name if sh is not None else "?"
        tex = {k: v for k, v in mt["m_SavedProperties"]["m_TexEnvs"]}
        fl = {k: v for k, v in mt["m_SavedProperties"]["m_Floats"]}
        col = {k: v for k, v in mt["m_SavedProperties"]["m_Colors"]}
        skyd = dict(material=mt["m_Name"], shader=shn, rotation=round(fl.get("_Rotation", 0.0), 4),
                    exposure=round(fl.get("_Exposure", 1.0), 4), tint=_col(col.get("_Tint", {"r": .5, "g": .5, "b": .5, "a": .5})),
                    _tex={k: (level.res(v["m_Texture"], sky.assets_file)) for k, v in tex.items()})
    refl = level.res(rs["m_CustomReflection"]) if rs["m_DefaultReflectionMode"] == 1 else level.res(rs["m_GeneratedSkyboxReflection"])
    sh = rs["m_AmbientProbe"]
    probe = [round(sh["sh[%2d]" % i], 8) for i in range(27)]
    env = dict(
        fog=dict(on=bool(rs["m_Fog"]), mode=rs["m_FogMode"], color=_col(rs["m_FogColor"]), density=rs["m_FogDensity"],
                 start=rs["m_LinearFogStart"], end=rs["m_LinearFogEnd"]),
        ambient=dict(mode=rs["m_AmbientMode"], sky=_col(rs["m_AmbientSkyColor"]), equator=_col(rs["m_AmbientEquatorColor"]),
                     ground=_col(rs["m_AmbientGroundColor"]), intensity=rs["m_AmbientIntensity"], probe=probe),
        reflection=dict(mode=rs["m_DefaultReflectionMode"], intensity=rs["m_ReflectionIntensity"], bounces=rs["m_ReflectionBounces"]),
        lights=lights(level),
    )
    return env, skyd, refl


# ------------------------------------------------------------------------------------------- 6-sided -> cubemap
FACE_ORDER = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"]
SIX = {"+Z": "_FrontTex", "-Z": "_BackTex", "+X": "_LeftTex", "-X": "_RightTex", "+Y": "_UpTex", "-Y": "_DownTex"}


def _edge(img, side, n=64):
    """mean color strip along an edge, sampled at n points, in reading order (left->right / top->bottom)"""
    w, h = img.size
    small = img.resize((n, n), Image.BOX).convert("RGB")
    px = small.load()
    if side == "top":
        return [px[i, 0] for i in range(n)]
    if side == "bottom":
        return [px[i, n - 1] for i in range(n)]
    if side == "left":
        return [px[0, i] for i in range(n)]
    return [px[n - 1, i] for i in range(n)]


def _diff(a, b):
    return sum(abs(x[k] - y[k]) for x, y in zip(a, b) for k in range(3)) / (3.0 * len(a))


def sky_faces_from_six(views):
    """views: face -> camera-view image (PIL, top-down, upright). Returns (faces in cube orientation, report).
    Cube orientation (memory row 0 = top, as Unity stores cubemaps): side faces = the views as they are; +Y = looking up
    with image up = -Z; -Y = looking down with image up = +Z. Top/bottom rotations are chosen by edge continuity."""
    F, R, B, L = views["+Z"], views["+X"], views["-Z"], views["-X"]
    rep = {}
    out = {"+X": R, "-X": L, "+Z": F, "-Z": B}
    for face, cand in (("+Y", views["+Y"]), ("-Y", views["-Y"])):
        best = None
        for rot in (0, 90, 180, 270):
            img = cand.rotate(rot, expand=True)
            if face == "+Y":
                # +Y image: bottom edge touches +Z (F top, left->right = -x->+x), right edge touches +X (R top,
                # left->right = +z->-z, i.e. bottom->top), top edge touches -Z (B top, left->right = +x->-x),
                # left edge touches -X (L top, left->right = -z->+z, i.e. top->bottom)
                d = (_diff(_edge(img, "bottom"), _edge(F, "top")) + _diff(_edge(img, "right")[::-1], _edge(R, "top"))
                     + _diff(_edge(img, "top")[::-1], _edge(B, "top")) + _diff(_edge(img, "left"), _edge(L, "top")))
            else:
                # -Y image: top edge touches +Z (F bottom, -x->+x), right edge touches +X (R bottom, +z->-z = top->bottom),
                # bottom edge touches -Z (B bottom, +x->-x), left edge touches -X (L bottom, -z->+z = bottom->top)
                d = (_diff(_edge(img, "top"), _edge(F, "bottom")) + _diff(_edge(img, "right"), _edge(R, "bottom"))
                     + _diff(_edge(img, "bottom")[::-1], _edge(B, "bottom")) + _diff(_edge(img, "left")[::-1], _edge(L, "bottom")))
            if best is None or d < best[0]:
                best = (d, rot, img)
        out[face] = best[2]
        rep[face] = {"rotation": best[1], "edge_error": round(best[0] / 4, 2)}
    # side seams for the report
    rep["side_seams"] = round((_diff(_edge(F, "right"), _edge(R, "left")) + _diff(_edge(R, "right"), _edge(B, "left"))
                               + _diff(_edge(B, "right"), _edge(L, "left")) + _diff(_edge(L, "right"), _edge(F, "left"))) / 4, 2)
    return out, rep


def dir_to_face(d):
    x, y, z = d
    ax, ay, az = abs(x), abs(y), abs(z)
    if ax >= ay and ax >= az:
        return ("+X", -z / ax, -y / ax) if x > 0 else ("-X", z / ax, -y / ax)
    if ay >= az:
        return ("+Y", x / ay, z / ay) if y > 0 else ("-Y", x / ay, -z / ay)
    return ("+Z", x / az, -y / az) if z > 0 else ("-Z", -x / az, -y / az)


def sample_cube(faces, d):
    """faces: face -> PIL image (memory row 0 = top); nearest sample"""
    f, sc, tc = dir_to_face(d)
    img = faces[f]
    w, h = img.size
    s = min(w - 1, max(0, int((sc + 1) * 0.5 * w)))
    t = min(h - 1, max(0, int((tc + 1) * 0.5 * h)))
    return img.getpixel((s, t))


def rot_y(d, deg):
    a = math.radians(deg)
    c, s = math.cos(a), math.sin(a)
    x, y, z = d
    return (c * x + s * z, y, -s * x + c * z)


def compare_with_capture(my_faces, rotation, capture_faces):
    """mean color difference over upper-hemisphere directions between our cubemap (seen through the skybox rotation)
    and H3VR's own reflection capture; also the same with the rotation reversed, as a control"""
    def score(sign):
        tot, n = 0.0, 0
        for i in range(24):
            for j in range(1, 6):
                az = 2 * math.pi * i / 24
                el = math.radians(12 + j * 12)
                d = (math.cos(el) * math.sin(az), math.sin(el), math.cos(el) * math.cos(az))
                ours = sample_cube(my_faces, rot_y(d, sign * rotation))
                theirs = sample_cube(capture_faces, d)
                tot += sum(abs(ours[k] - theirs[k]) for k in range(3)) / 3.0
                n += 1
        return tot / n
    # Unity's skybox shaders rotate the sky mesh by RotateAroundYInDegrees(v, rotation) (x' = cos x - sin z,
    # z' = sin x + cos z) and sample with the unrotated position, so a view direction d samples rot_y(d, +rotation)
    return {"rotation_as_unity": round(score(1), 2), "rotation_reversed": round(score(-1), 2)}


def normalize_brightness(img):
    st = ImageStat.Stat(img.convert("L"))
    m = st.mean[0] or 1
    return img.point(lambda v: min(255, int(v * 128.0 / m)))

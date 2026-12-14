"""Mesh extraction and the compact mesh blob format.

Blob layout (little endian, every section starts on a 4-byte boundary):
  positions   float32 x3 per vertex
  normals     int8 x4 per vertex (snorm: x, y, z, 0)            if flags & 1
  tangents    int8 x4 per vertex (snorm: x, y, z, w = +-127)    if flags & 2
  uv0         float32 x2 per vertex                            if flags & 4
  indices     uint16 (or uint32 if flags & 16), all submeshes back to back
The index entry (scene.json "meshes") gives the vertex count, the flags, and per submesh [first index, index count].
"""
import array
import hashlib
import math

from . import umath

F_NORMALS, F_TANGENTS, F_UV0, F_UV1, F_IDX32, F_COLOR, F_RECALC_TAN = 1, 2, 4, 8, 16, 32, 64


class MeshData:
    __slots__ = ("pos", "nrm", "tan", "uv0", "uv1", "col", "subs", "name", "uv1_out", "col_out", "recalc_tan", "layer_of")

    def __init__(self):
        self.pos, self.nrm, self.tan, self.uv0, self.uv1, self.col = [], None, None, None, None, None
        self.subs = []          # list of flat index lists (triangles)
        self.name = ""
        self.uv1_out = None     # second uv set written to the cache (ground detail maps)
        self.col_out = None     # vertex colors written to the cache (ground tint), RGBA 0..1
        self.recalc_tan = False
        self.layer_of = None # the plugin computes tangents (normal-mapped ground)

    @property
    def vcount(self):
        return len(self.pos)

    @property
    def tris(self):
        return sum(len(s) // 3 for s in self.subs)


class MeshCache:
    """processed UnityPy MeshHandlers, one per source mesh"""

    def __init__(self):
        self.h = {}

    def get(self, obj):
        from UnityPy.helpers.MeshHelper import MeshHandler
        k = (obj.assets_file.name, obj.path_id)
        if k not in self.h:
            mesh = obj.read()
            hd = MeshHandler(mesh)
            hd.process()
            subs = []
            for s in mesh.m_SubMeshes:
                first = s.firstByte // (2 if hd.m_Use16BitIndices else 4)
                subs.append(dict(first=first, count=s.indexCount, topology=int(s.topology),
                                 fv=getattr(s, "firstVertex", 0), vc=getattr(s, "vertexCount", 0)))
            self.h[k] = (mesh.m_Name, hd, subs)
        return self.h[k]


def extract(cache, obj, sub_first=None, sub_count=None, matrix=None, want_colors=False, want_uv1=False):
    """MeshData for submeshes [sub_first, sub_first+sub_count) of a mesh (all when None), only the vertices they use,
    optionally transformed by `matrix` (positions, normals, tangents; winding flipped for mirrored matrices)"""
    name, hd, subs = cache.get(obj)
    if sub_first is None:
        sub_first, sub_count = 0, len(subs)
    chosen = subs[sub_first:sub_first + sub_count]
    ib = hd.m_IndexBuffer
    idx_lists = []
    used_min, used_max = None, None
    for s in chosen:
        if s["topology"] != 0:          # triangles only (Unity 5.6 static meshes)
            idx_lists.append([])
            continue
        lst = list(ib[s["first"]:s["first"] + s["count"]])
        if lst:
            mn, mx = min(lst), max(lst)
            used_min = mn if used_min is None else min(used_min, mn)
            used_max = mx if used_max is None else max(used_max, mx)
        idx_lists.append(lst)
    md = MeshData()
    md.name = name
    if used_min is None:
        md.subs = idx_lists
        return md
    base, end = used_min, used_max + 1
    V = hd.m_Vertices
    md.pos = [tuple(v[:3]) for v in V[base:end]]
    if hd.m_Normals:
        md.nrm = [tuple(n[:3]) for n in hd.m_Normals[base:end]]
    if hd.m_Tangents:
        md.tan = [tuple(t[:4]) for t in hd.m_Tangents[base:end]]
    if hd.m_UV0:
        md.uv0 = [tuple(u[:2]) for u in hd.m_UV0[base:end]]
    if want_uv1 and hd.m_UV1:
        md.uv1 = [tuple(u[:2]) for u in hd.m_UV1[base:end]]
    if want_colors and hd.m_Colors:
        md.col = [tuple(c[:4]) for c in hd.m_Colors[base:end]]
    md.subs = [[i - base for i in lst] for lst in idx_lists]
    if matrix is not None:
        transform(md, matrix)
    return md


def transform(md, m):
    md.pos = [umath.point(m, p) for p in md.pos]
    nm = umath.normal_matrix(m)
    if md.nrm:
        md.nrm = [umath.normalize(umath.vector(nm, n)) for n in md.nrm]
    mirrored = umath.det3(m) < 0
    if md.tan:
        sgn = -1.0 if mirrored else 1.0
        md.tan = [umath.normalize(umath.vector(m, t[:3])) + (t[3] * sgn,) for t in md.tan]
    if mirrored:
        for lst in md.subs:
            for i in range(0, len(lst) - 2, 3):
                lst[i + 1], lst[i + 2] = lst[i + 2], lst[i + 1]


def bounds(pos):
    if not pos:
        return [0, 0, 0, 0, 0, 0]
    xs = [p[0] for p in pos]
    ys = [p[1] for p in pos]
    zs = [p[2] for p in pos]
    return [min(xs), min(ys), min(zs), max(xs), max(ys), max(zs)]


def _snorm8(vals):
    out = array.array("b")
    for v in vals:
        q = int(round(v * 127.0))
        out.append(127 if q > 127 else (-127 if q < -127 else q))
    return out


def pack(md, keep_normals=True, keep_tangents=True, keep_uv=True):
    """-> (flags, blob bytes, submesh ranges, bounds)"""
    v = md.vcount
    flags = 0
    parts = [array.array("f", [c for p in md.pos for c in p]).tobytes()]
    if keep_normals and md.nrm and len(md.nrm) == v:
        flags |= F_NORMALS
        parts.append(_snorm8([c for n in md.nrm for c in (n[0], n[1], n[2], 0.0)]).tobytes())
    if keep_tangents and md.tan and len(md.tan) == v:
        flags |= F_TANGENTS
        parts.append(_snorm8([c for t in md.tan for c in (t[0], t[1], t[2], 1.0 if t[3] >= 0 else -1.0)]).tobytes())
    if keep_uv and md.uv0 and len(md.uv0) == v:
        flags |= F_UV0
        parts.append(array.array("f", [c for u in md.uv0 for c in u]).tobytes())
    if keep_uv and getattr(md, "uv1_out", None) and len(md.uv1_out) == v:
        # a second UV set for the plugin (ground detail maps); H3VR's own uv1 is only read for baking
        flags |= F_UV1
        parts.append(array.array("f", [c for u in md.uv1_out for c in u]).tobytes())
    if getattr(md, "col_out", None) and len(md.col_out) == v:
        flags |= F_COLOR
        parts.append(bytes(max(0, min(255, int(round(c * 255)))) for col in md.col_out for c in col))
    if getattr(md, "recalc_tan", False):
        flags |= F_RECALC_TAN
    big = v > 65535
    if big:
        flags |= F_IDX32
    ranges, start = [], 0
    allidx = array.array("I" if big else "H")
    for lst in md.subs:
        allidx.extend(lst)
        ranges.append([start, len(lst)])
        start += len(lst)
    ib = allidx.tobytes()
    if len(ib) % 4:
        ib += b"\0\0"
    parts.append(ib)
    return flags, b"".join(parts), ranges, bounds(md.pos)


def unpack(blob, v, flags, nidx):
    """inverse of pack (for verification): dict of lists"""
    import struct
    o = 0
    pos = struct.unpack_from("<%df" % (3 * v), blob, o)
    o += 12 * v
    out = {"pos": [pos[i:i + 3] for i in range(0, len(pos), 3)]}
    if flags & F_NORMALS:
        n = struct.unpack_from("<%db" % (4 * v), blob, o)
        o += 4 * v
        out["nrm"] = [tuple(c / 127.0 for c in n[i:i + 3]) for i in range(0, len(n), 4)]
    if flags & F_TANGENTS:
        t = struct.unpack_from("<%db" % (4 * v), blob, o)
        o += 4 * v
        out["tan"] = [tuple(c / 127.0 for c in t[i:i + 4]) for i in range(0, len(t), 4)]
    if flags & F_UV0:
        u = struct.unpack_from("<%df" % (2 * v), blob, o)
        o += 8 * v
        out["uv0"] = [u[i:i + 2] for i in range(0, len(u), 2)]
    if flags & F_UV1:
        u = struct.unpack_from("<%df" % (2 * v), blob, o)
        o += 8 * v
        out["uv1"] = [u[i:i + 2] for i in range(0, len(u), 2)]
    if flags & F_COLOR:
        out["col"] = [tuple(c / 255.0 for c in blob[o + 4 * i:o + 4 * i + 4]) for i in range(v)]
        o += 4 * v
    if flags & F_IDX32:
        out["idx"] = list(struct.unpack_from("<%dI" % nidx, blob, o))
    else:
        out["idx"] = list(struct.unpack_from("<%dH" % nidx, blob, o))
    return out


def digest(blob):
    return hashlib.sha1(blob).hexdigest()


def area_xz(md):
    a = 0.0
    P = md.pos
    for lst in md.subs:
        for i in range(0, len(lst) - 2, 3):
            p0, p1, p2 = P[lst[i]], P[lst[i + 1]], P[lst[i + 2]]
            a += abs((p1[0] - p0[0]) * (p2[2] - p0[2]) - (p2[0] - p0[0]) * (p1[2] - p0[2])) * 0.5
    return a


def fix_normals(md):
    """normals for meshes that have none (from the triangles, area-weighted)"""
    acc = [[0.0, 0.0, 0.0] for _ in md.pos]
    P = md.pos
    for lst in md.subs:
        for i in range(0, len(lst) - 2, 3):
            a, b, c = lst[i], lst[i + 1], lst[i + 2]
            e1 = [P[b][k] - P[a][k] for k in range(3)]
            e2 = [P[c][k] - P[a][k] for k in range(3)]
            n = (e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0])
            for vi in (a, b, c):
                for k in range(3):
                    acc[vi][k] += n[k]
    md.nrm = [umath.normalize(n) if math.sqrt(sum(x * x for x in n)) > 0 else (0.0, 1.0, 0.0) for n in acc]

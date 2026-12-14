"""Walk an H3VR (Unity 5.6) scene file: hierarchy, world matrices, active state, components, PPtr resolution, and the
class names of MonoBehaviours (H3VR's files have no type trees for scripts, so script fields are read from raw bytes
where needed)."""
import struct

from . import umath


class Level:
    def __init__(self, files, name):
        self.files = files
        self.name = name
        self.sf = files[name]
        self.O = self.sf.objects
        self.gos, self.trs = {}, {}
        for pid, o in self.O.items():
            n = o.type.name
            if n == "GameObject":
                self.gos[pid] = o.read_typetree()
            elif n in ("Transform", "RectTransform"):
                self.trs[pid] = o.read_typetree()
        self.go2tr = {t["m_GameObject"]["m_PathID"]: pid for pid, t in self.trs.items()}
        self._world = {}
        self._path = {}
        self._script = {}
        self._tt = {}

    # ------------------------------------------------------------------ references
    def file_of(self, sf, fid):
        if fid == 0:
            return sf
        ext = sf.externals[fid - 1].path.replace("\\", "/").split("/")[-1]
        return self.files.get(ext)

    def ext_name(self, sf, fid):
        if fid == 0:
            return sf.name.replace("\\", "/").split("/")[-1]
        return sf.externals[fid - 1].path.replace("\\", "/").split("/")[-1]

    def res(self, pptr, sf=None):
        """ObjectReader for a PPtr dict, or None (null / file not loaded)"""
        sf = sf or self.sf
        fid, pid = pptr["m_FileID"], pptr["m_PathID"]
        if pid == 0:
            return None
        f = self.file_of(sf, fid)
        return f.objects.get(pid) if f is not None else None

    def key(self, obj):
        return (obj.assets_file.name.replace("\\", "/").split("/")[-1], obj.path_id)

    def tt(self, obj):
        k = self.key(obj)
        if k not in self._tt:
            self._tt[k] = obj.read_typetree()
        return self._tt[k]

    _shader_names = {}

    def shader_name(self, mat_obj):
        """the shader name of a material (cached: reading a Shader object parses its whole compiled blob)"""
        mt = self.tt(mat_obj)
        sp = mt["m_Shader"]
        f = self.file_of(mat_obj.assets_file, sp["m_FileID"])
        k = (f.name if f is not None else "?", sp["m_PathID"])
        if k in Level._shader_names:
            return Level._shader_names[k]
        name = "?"
        sh = f.objects.get(sp["m_PathID"]) if f is not None else None
        if sh is not None:
            try:
                s = sh.read()
                pf = getattr(s, "m_ParsedForm", None)
                name = pf.m_Name if pf is not None else getattr(s, "m_Name", "?")
            except Exception:
                pass
        Level._shader_names[k] = name
        return name

    # ------------------------------------------------------------------ hierarchy
    def go_of_tr(self, tpid):
        return self.trs[tpid]["m_GameObject"]["m_PathID"]

    def parent_tr(self, tpid):
        f = self.trs[tpid]["m_Father"]["m_PathID"]
        return f if f else None

    def world(self, tpid):
        if tpid in self._world:
            return self._world[tpid]
        t = self.trs[tpid]
        lp, lr, ls = t["m_LocalPosition"], t["m_LocalRotation"], t["m_LocalScale"]
        local = umath.trs((lp["x"], lp["y"], lp["z"]), (lr["x"], lr["y"], lr["z"], lr["w"]), (ls["x"], ls["y"], ls["z"]))
        p = self.parent_tr(tpid)
        m = umath.mul(self.world(p), local) if p is not None else local
        self._world[tpid] = m
        return m

    def world_of_go(self, gpid):
        return self.world(self.go2tr[gpid])

    def path(self, gpid):
        if gpid in self._path:
            return self._path[gpid]
        tp = self.go2tr[gpid]
        parts = []
        while tp is not None:
            parts.append(self.gos[self.go_of_tr(tp)]["m_Name"])
            tp = self.parent_tr(tp)
        p = "/".join(reversed(parts))
        self._path[gpid] = p
        return p

    def active(self, gpid):
        tp = self.go2tr[gpid]
        while tp is not None:
            if not self.gos[self.go_of_tr(tp)]["m_IsActive"]:
                return False
            tp = self.parent_tr(tp)
        return True

    def ancestors(self, gpid):
        """game object ids from the object itself up to its root"""
        out = []
        tp = self.go2tr[gpid]
        while tp is not None:
            out.append(self.go_of_tr(tp))
            tp = self.parent_tr(tp)
        return out

    def roots(self):
        return [self.go_of_tr(p) for p, t in self.trs.items() if not t["m_Father"]["m_PathID"]]

    def children(self, gpid):
        return [self.go_of_tr(c["m_PathID"]) for c in self.trs[self.go2tr[gpid]]["m_Children"]]

    def components(self, gpid):
        out = []
        for c in self.gos[gpid]["m_Component"]:
            o = self.O.get(c["component"]["m_PathID"])
            if o is not None:
                out.append(o)
        return out

    def component(self, gpid, type_name):
        for o in self.components(gpid):
            if o.type.name == type_name:
                return o
        return None

    def find(self, name, under=None):
        """game objects whose name is `name` (optionally below a root path prefix)"""
        out = []
        for gpid, g in self.gos.items():
            if g["m_Name"] == name and (under is None or self.path(gpid).startswith(under)):
                out.append(gpid)
        return out

    # ------------------------------------------------------------------ scripts
    def script_class(self, mb):
        """class name of a MonoBehaviour ObjectReader (from its m_Script PPtr in the raw bytes)"""
        k = self.key(mb)
        if k in self._script:
            return self._script[k]
        raw = mb.get_raw_data()
        fid, pid = struct.unpack_from("<iq", raw, 16)
        name = "?"
        try:
            f = self.file_of(mb.assets_file, fid)
            so = f.objects.get(pid) if f else None
            if so is not None:
                name = so.read().m_ClassName
        except Exception:
            pass
        self._script[k] = name
        return name

    def scripts(self, gpid):
        return [(self.script_class(o), o) for o in self.components(gpid) if o.type.name == "MonoBehaviour"]

    @staticmethod
    def mb_name(mb):
        raw = mb.get_raw_data()
        n = struct.unpack_from("<i", raw, 28)[0]
        return raw[32:32 + n].decode("utf-8", "replace")

    @staticmethod
    def mb_fields(mb):
        """raw bytes of a MonoBehaviour after its m_Name (the script's own fields)"""
        raw = mb.get_raw_data()
        n = struct.unpack_from("<i", raw, 28)[0]
        p = (32 + n + 3) & ~3
        return raw[p:]

    def pmat(self, gpid):
        """H3VR's PMat on this object: (PMaterialDefinition name, MatDef name) or None"""
        for cls, mb in self.scripts(gpid):
            if cls != "PMat":
                continue
            rest = self.mb_fields(mb)
            names = []
            for off in (0, 12):
                if off + 12 > len(rest):
                    names.append(None)
                    continue
                fid, pid = struct.unpack_from("<iq", rest, off)
                o = None
                if pid:
                    f = self.file_of(mb.assets_file, fid)
                    o = f.objects.get(pid) if f else None
                names.append(self.mb_name(o) if o is not None and o.type.name == "MonoBehaviour" else None)
            return tuple(names)
        return None

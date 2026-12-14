"""H3VR's default vault scenes (VaultFileWrapper MonoBehaviours spawned by FVRSceneSettings at level start): every
element's ObjectID, type, world position, forward, up, and attachment indices. The serialized layout per element is
<int Index> <string ObjectID> <string Type> <pos 3f> <forward 3f> <up 3f> <int attachedTo> <int mountedTo>
<List<FireArmRoundClass> LoadedRoundsInChambers> <List<FireArmRoundClass> LoadedRoundsInMag> <List<int> GenericInts>
<List<string> GenericStrings> <List<Vector3> GenericVector3s> <List<Quaternion> GenericRotations> <Flags dictionary>
(H3VR's FistVR.VaultElement; lists are an int count then the items)."""
import re
import struct

TYPES = (b"object", b"firearm", b"magazine", b"magazineL", b"clip", b"attachment", b"speedloader")
_PAT = re.compile(rb"(" + rb"|".join(re.escape(struct.pack("<i", len(t)) + t) for t in TYPES) + rb")")


def _string_before(raw, end):
    """the length-prefixed ASCII string that ends (before 4-byte padding) at `end`"""
    j = end - 1
    while j > 0 and raw[j] == 0:
        j -= 1
    for L in range(1, 96):
        st = j + 1 - L
        if st < 4:
            break
        if struct.unpack_from("<i", raw, st - 4)[0] == L and all(32 <= c < 127 for c in raw[st:st + L]):
            return raw[st:st + L].decode("ascii"), st - 4
    return None, None


def parse(raw):
    out = []
    for m in _PAT.finditer(raw):
        tlen = struct.unpack_from("<i", raw, m.start())[0]
        typ = raw[m.start() + 4:m.start() + 4 + tlen].decode("ascii")
        after = m.start() + 4 + tlen
        after += (-after) % 4
        oid, at = _string_before(raw, m.start())
        if oid is None or after + 44 > len(raw):
            continue
        f = struct.unpack_from("<9f", raw, after)
        if not all(abs(v) < 1e5 for v in f):
            continue
        att = struct.unpack_from("<2i", raw, after + 36)
        flags = _flags(raw, after + 44)
        index = struct.unpack_from("<i", raw, at - 4)[0] if at >= 4 else -1
        chambers, mag = _rounds(raw, after + 44)
        out.append(dict(id=oid, type=typ, index=index, pos=[round(v, 5) for v in f[0:3]], forward=[round(v, 5) for v in f[3:6]],
                        up=[round(v, 5) for v in f[6:9]], attached=att[0], mount=att[1], flags=flags,
                        chambers=chambers, rounds=mag))
    return out


def _int_list(raw, o):
    n = struct.unpack_from("<i", raw, o)[0]
    if not 0 <= n < 1000:
        raise ValueError
    return list(struct.unpack_from("<%di" % n, raw, o + 4)), o + 4 + 4 * n


def _rounds(raw, o):
    """LoadedRoundsInChambers and LoadedRoundsInMag: FireArmRoundClass values (ints), in H3VR's order"""
    try:
        ch, o = _int_list(raw, o)
        mag, o = _int_list(raw, o)
        return ch, mag
    except (ValueError, struct.error):
        return [], []


def _read_str(raw, o):
    n = struct.unpack_from("<i", raw, o)[0]
    if not 0 <= n < 200:
        raise ValueError
    v = raw[o + 4:o + 4 + n].decode("ascii")
    o += 4 + n
    return v, o + (-o) % 4


def _flags(raw, start):
    """the element's flag dictionary (IsKinematicLocked, IsPickupLocked, ... -> 'True'/'False'/state names)"""
    k = raw.find(b"\x11\x00\x00\x00IsKinematicLocked", start, start + 400)
    if k < 4:
        return {}
    try:
        cnt = struct.unpack_from("<i", raw, k - 4)[0]
        o = k
        keys = []
        for _ in range(cnt):
            v, o = _read_str(raw, o)
            keys.append(v)
        cnt2 = struct.unpack_from("<i", raw, o)[0]
        o += 4
        vals = []
        for _ in range(cnt2):
            v, o = _read_str(raw, o)
            vals.append(v)
        return dict(zip(keys, vals))
    except (ValueError, struct.error, UnicodeDecodeError):
        return {}

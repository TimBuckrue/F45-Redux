"""Texture conversion: H3VR Texture2D/Cubemap data -> GPU-ready blocks the plugin uploads with LoadRawTextureData /
SetPixelData (DXT1, DXT5, BC6H, BC7, RGB24, RGBA32 kept as they are; crunched textures unpacked and given mipmaps).

Cache files:
  .f45t  b'F45T' u16 version, u16 flags (1 = linear), u32 width, u32 height, u32 unity TextureFormat, u32 mip count,
         u32 data length, then the data (mip 0 first, Unity's own layout)
  .f45c  b'F45C' u16 version, u16 flags (1 = linear), u32 face size, u32 unity TextureFormat, u32 mip count,
         u32 bytes per face (all mips), then six faces (+X, -X, +Y, -Y, +Z, -Z), each mip 0 first
"""
import struct

import etcpak
import texture2ddecoder
from PIL import Image

DXT1, DXT5, BC6H, BC7, DXT1C, DXT5C, RGB24, RGBA32, ARGB32, ALPHA8 = 10, 12, 24, 25, 28, 29, 3, 4, 5, 1
BLOCK = {DXT1: 8, DXT5: 16, BC6H: 16, BC7: 16}
PIXEL = {RGB24: 3, RGBA32: 4, ARGB32: 4, ALPHA8: 1}
NAMES = {DXT1: "DXT1", DXT5: "DXT5", BC6H: "BC6H", BC7: "BC7", DXT1C: "DXT1Crunched", DXT5C: "DXT5Crunched",
         RGB24: "RGB24", RGBA32: "RGBA32", ARGB32: "ARGB32", ALPHA8: "Alpha8"}


def level_size(fmt, w, h):
    w, h = max(1, w), max(1, h)
    if fmt in BLOCK:
        return ((w + 3) // 4) * ((h + 3) // 4) * BLOCK[fmt]
    return w * h * PIXEL[fmt]


def chain_size(fmt, w, h, mips):
    n = 0
    for i in range(mips):
        n += level_size(fmt, w >> i, h >> i)
    return n


def full_mips(w, h):
    n, m = 1, max(w, h)
    while m > 1:
        m >>= 1
        n += 1
    return n


DATA_DIR = None     # the install's h3vr_Data (set by the extractor): stream files are read straight from disk


def read_stream(path, offset, size, assets_file=None):
    """bytes of a .resS / .resource stream. Read from the file itself: UnityPy's shared resource readers have returned
    wrong bytes in a long extraction (crunch data that crashed the decoder, audio FMOD could not open)."""
    import os
    name = path.replace("\\", "/").split("/")[-1]
    if DATA_DIR and os.path.isfile(os.path.join(DATA_DIR, name)):
        with open(os.path.join(DATA_DIR, name), "rb") as f:
            f.seek(offset)
            data = f.read(size)
        if len(data) != size:
            raise IOError(f"{name}: wanted {size} bytes at {offset}, got {len(data)}")
        return data
    from UnityPy.helpers.ResourceReader import get_resource_data
    return bytes(get_resource_data(path, assets_file, offset, size))


def raw_data(tex):
    """the texture's bytes (inline or from its .resS / .resource stream)"""
    sd = getattr(tex, "m_StreamData", None)
    if sd is not None and sd.path:
        return read_stream(sd.path, sd.offset, sd.size, tex.object_reader.assets_file)
    return bytes(tex.image_data)


def decode_level(fmt, data, w, h):
    """one level -> PIL RGBA image"""
    if fmt == DXT1:
        b = texture2ddecoder.decode_bc1(data, w, h)
    elif fmt == DXT5:
        b = texture2ddecoder.decode_bc3(data, w, h)
    elif fmt == BC7:
        b = texture2ddecoder.decode_bc7(data, w, h)
    elif fmt == RGB24:
        return Image.frombytes("RGB", (w, h), data[:w * h * 3]).convert("RGBA")
    elif fmt == RGBA32:
        return Image.frombytes("RGBA", (w, h), data[:w * h * 4])
    elif fmt == ARGB32:
        return Image.frombytes("RGBA", (w, h), data[:w * h * 4], "raw", "ARGB")
    else:
        raise ValueError("cannot decode format %s" % fmt)
    return Image.frombytes("RGBA", (w, h), b, "raw", "BGRA")


def unity_rows_to_image(img):
    """Unity stores texture rows bottom-up; PIL images are top-down (for previews only)"""
    return img.transpose(Image.FLIP_TOP_BOTTOM)


def encode(img, fmt):
    rgba = img.convert("RGBA").tobytes()
    w, h = img.size
    if w % 4 or h % 4:          # etcpak works on whole blocks: pad the small mips
        pw, ph = max(4, (w + 3) // 4 * 4), max(4, (h + 3) // 4 * 4)
        pad = Image.new("RGBA", (pw, ph))
        pad.paste(img.convert("RGBA"), (0, 0))
        rgba = pad.tobytes()
        w, h = pw, ph
    if fmt == DXT1:
        return etcpak.compress_bc1(rgba, w, h)
    if fmt == DXT5:
        return etcpak.compress_bc3(rgba, w, h)
    if fmt == BC7:
        return etcpak.compress_bc7(rgba, w, h, None)
    raise ValueError(fmt)


def build_chain(img, fmt, mips=None):
    """encode an image and its box-filtered mip chain; img is in Unity row order (bottom-up)"""
    w, h = img.size
    mips = mips or full_mips(w, h)
    out = []
    cur = img.convert("RGBA")
    for i in range(mips):
        lw, lh = max(1, w >> i), max(1, h >> i)
        if cur.size != (lw, lh):
            cur = cur.resize((lw, lh), Image.BOX)
        out.append(encode(cur, fmt)[:level_size(fmt, lw, lh)])
    return b"".join(out), mips


def unpack_crunch(data, expected):
    """texture2ddecoder.unpack_crunch (Unity 5.6 = original crunch) in a child process, retried (see crunch_worker.py)"""
    import os
    import subprocess
    import sys
    worker = os.path.join(os.path.dirname(os.path.abspath(__file__)), "crunch_worker.py")
    last = None
    for attempt in range(4):
        r = subprocess.run([sys.executable, "-I", worker], input=data, capture_output=True)
        if r.returncode == 0 and len(r.stdout) >= expected:
            return r.stdout
        last = f"exit {r.returncode}, {len(r.stdout)} bytes, {r.stderr[-300:].decode('utf-8', 'replace')}"
    raise RuntimeError("crunch unpacking failed 4 times: " + last)


def convert_texture2d(tex):
    """(unity format, width, height, mips, data) ready for LoadRawTextureData"""
    fmt = int(tex.m_TextureFormat)
    w, h, mips = tex.m_Width, tex.m_Height, max(1, tex.m_MipCount)
    data = raw_data(tex)
    if fmt in (DXT1C, DXT5C):
        base = DXT1 if fmt == DXT1C else DXT5
        lvl0 = unpack_crunch(data, level_size(base, w, h))
        img = decode_level(base, lvl0, w, h)
        rest, n = build_chain(img.resize((max(1, w >> 1), max(1, h >> 1)), Image.BOX), base, mips - 1) if mips > 1 else (b"", 0)
        return base, w, h, mips, lvl0[:level_size(base, w, h)] + rest
    if fmt in BLOCK or fmt in PIXEL:
        need = chain_size(fmt, w, h, mips)
        if len(data) < need:
            raise ValueError(f"{tex.m_Name}: {len(data)} bytes, expected {need}")
        if fmt == ARGB32:   # Unity on PC wants RGBA32 for LoadRawTextureData of our own textures: swizzle
            b = bytearray(data[:need])
            for i in range(0, len(b), 4):
                a, r, g, bb = b[i:i + 4]
                b[i:i + 4] = bytes((r, g, bb, a))
            return RGBA32, w, h, mips, bytes(b)
        return fmt, w, h, mips, data[:need]
    raise ValueError(f"{tex.m_Name}: unsupported format {fmt}")


def level0_image(tex):
    """the texture's top level as an RGBA PIL image in Unity row order (for conversions and previews)"""
    fmt = int(tex.m_TextureFormat)
    w, h = tex.m_Width, tex.m_Height
    data = raw_data(tex)
    if fmt in (DXT1C, DXT5C):
        fmt = DXT1 if fmt == DXT1C else DXT5
        data = unpack_crunch(data, level_size(fmt, w, h))
    return decode_level(fmt, data, w, h)


def dxt5_opaque(data):
    """every DXT5 block's alpha set to 255 (alpha endpoints 255/255, indices 0); the color half is untouched"""
    b = bytearray(data)
    for i in range(0, len(b) - 15, 16):
        b[i:i + 8] = b"\xff\xff\x00\x00\x00\x00\x00\x00"
    return bytes(b)


def pack_f45t(fmt, w, h, mips, data, linear):
    return struct.pack("<4sHHIIIII", b"F45T", 1, 1 if linear else 0, w, h, fmt, mips, len(data)) + data


def read_f45t(buf):
    magic, ver, flags, w, h, fmt, mips, n = struct.unpack_from("<4sHHIIIII", buf, 0)
    if magic != b"F45T":
        raise ValueError("not an F45T file")
    return dict(version=ver, linear=bool(flags & 1), width=w, height=h, format=fmt, mips=mips, data=buf[28:28 + n])


def pack_f45c(fmt, size, mips, faces, linear):
    per = len(faces[0])
    assert all(len(f) == per for f in faces) and len(faces) == 6
    return struct.pack("<4sHHIIII", b"F45C", 1, 1 if linear else 0, size, fmt, mips, per) + b"".join(faces)


def read_f45c(buf):
    magic, ver, flags, size, fmt, mips, per = struct.unpack_from("<4sHHIIII", buf, 0)
    if magic != b"F45C":
        raise ValueError("not an F45C file")
    return dict(version=ver, linear=bool(flags & 1), size=size, format=fmt, mips=mips, face_bytes=per,
                faces=[buf[24 + i * per:24 + (i + 1) * per] for i in range(6)])


def cubemap_faces(cube):
    """a Unity Cubemap's six face chains (Unity serializes face after face, each with all its mips)"""
    data = raw_data(cube)
    fmt = int(cube.m_TextureFormat)
    size, mips = cube.m_Width, max(1, cube.m_MipCount)
    per = chain_size(fmt, size, size, mips)
    if len(data) < per * 6:
        raise ValueError(f"{cube.m_Name}: {len(data)} bytes, expected {per * 6}")
    return fmt, size, mips, [data[i * per:(i + 1) * per] for i in range(6)]


def bc6h_preview(data, size):
    """decode one BC6H level to an 8-bit image (simple Reinhard tone map) for previews"""
    b = texture2ddecoder.decode_bc6(data, size, size)
    img = Image.frombytes("RGBA", (size, size), b, "raw", "BGRA")
    return img

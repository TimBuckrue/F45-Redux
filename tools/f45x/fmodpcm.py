"""Decode a Unity 5.6 AudioClip's FSB5 data to a WAV with the FMOD library that ships in RETUBED's Python
(fmod_toolkit/libfmod), through ctypes (fmod_toolkit's own wrapper needs pyfmodex, which RETUBED does not ship).
No audio device is opened (FMOD's no-sound output)."""
import ctypes
import os
import struct

FMOD_OK = 0
FMOD_OPENMEMORY = 0x00000800
FMOD_CREATESAMPLE = 0x00000100
FMOD_OUTPUTTYPE_NOSOUND = 2
FMOD_TIMEUNIT_PCMBYTES = 0x00000004
FMOD_SOUND_FORMAT_PCM16 = 2


def _dll():
    import importlib.util
    spec = importlib.util.find_spec("fmod_toolkit")     # not imported: its __init__ needs pyfmodex
    if spec is None or not spec.submodule_search_locations:
        raise RuntimeError("fmod_toolkit (FMOD library) not found")
    base = os.path.join(list(spec.submodule_search_locations)[0], "libfmod", "Windows")
    for root, _, files in os.walk(base):
        if "fmod.dll" in files:
            p = os.path.join(root, "fmod.dll")
            if ("x64" in root or "64" in root) or len(files) == 1:
                return ctypes.WinDLL(p)
    p = os.path.join(base, "fmod.dll")
    return ctypes.WinDLL(p)


class _ExInfo(ctypes.Structure):
    _fields_ = [("cbsize", ctypes.c_int), ("length", ctypes.c_uint)] + [("_rest", ctypes.c_byte * 512)]


def fsb_to_wav(data):
    """FSB5 bytes -> (wav bytes, channels, frequency, seconds)"""
    lib = _dll()
    system = ctypes.c_void_p()
    # FMOD_System_Create checks the header version it was built for; find the one this DLL accepts
    created = False
    for major in (0x0002,):
        for minor in range(0x00, 0x04):
            for patch in range(0x00, 0x40):
                v = (major << 16) | (minor << 8) | patch
                if lib.FMOD_System_Create(ctypes.byref(system), ctypes.c_uint(v)) == FMOD_OK:
                    created = True
                    break
            if created:
                break
    if not created:
        raise RuntimeError("FMOD_System_Create refused every 2.x header version")
    try:
        lib.FMOD_System_SetOutput(system, FMOD_OUTPUTTYPE_NOSOUND)
        r = lib.FMOD_System_Init(system, 4, 0, None)
        if r != FMOD_OK:
            raise RuntimeError("FMOD_System_Init: %d" % r)
        buf = ctypes.create_string_buffer(bytes(data), len(data))
        sound = ctypes.c_void_p()
        ok = False
        # the size of FMOD_CREATESOUNDEXINFO differs between FMOD versions: try the plausible ones
        for cb in range(200, 520, 4):
            ex = _ExInfo()
            ex.cbsize = cb
            ex.length = len(data)
            if lib.FMOD_System_CreateSound(system, buf, FMOD_OPENMEMORY | FMOD_CREATESAMPLE, ctypes.byref(ex), ctypes.byref(sound)) == FMOD_OK:
                ok = True
                break
        if not ok:
            raise RuntimeError("FMOD_System_CreateSound failed for every info size")
        n = ctypes.c_int()
        lib.FMOD_Sound_GetNumSubSounds(sound, ctypes.byref(n))
        snd = sound
        if n.value > 0:
            sub = ctypes.c_void_p()
            if lib.FMOD_Sound_GetSubSound(sound, 0, ctypes.byref(sub)) == FMOD_OK:
                snd = sub
        stype, fmt, ch, bits = ctypes.c_int(), ctypes.c_int(), ctypes.c_int(), ctypes.c_int()
        lib.FMOD_Sound_GetFormat(snd, ctypes.byref(stype), ctypes.byref(fmt), ctypes.byref(ch), ctypes.byref(bits))
        freq, prio = ctypes.c_float(), ctypes.c_int()
        lib.FMOD_Sound_GetDefaults(snd, ctypes.byref(freq), ctypes.byref(prio))
        length = ctypes.c_uint()
        lib.FMOD_Sound_GetLength(snd, ctypes.byref(length), FMOD_TIMEUNIT_PCMBYTES)
        p1, p2 = ctypes.c_void_p(), ctypes.c_void_p()
        l1, l2 = ctypes.c_uint(), ctypes.c_uint()
        r = lib.FMOD_Sound_Lock(snd, 0, length, ctypes.byref(p1), ctypes.byref(p2), ctypes.byref(l1), ctypes.byref(l2))
        if r != FMOD_OK:
            raise RuntimeError("FMOD_Sound_Lock: %d" % r)
        pcm = ctypes.string_at(p1, l1.value) + (ctypes.string_at(p2, l2.value) if p2.value and l2.value else b"")
        lib.FMOD_Sound_Unlock(snd, p1, p2, l1, l2)
        lib.FMOD_Sound_Release(sound)
        bits_v = bits.value or 16
        channels = ch.value or 2
        rate = int(freq.value) or 44100
        if fmt.value == 5:      # FMOD_SOUND_FORMAT_PCMFLOAT
            fmt_tag, bits_v = 3, 32
        else:
            fmt_tag = 1
        block = channels * bits_v // 8
        hdr = b"RIFF" + struct.pack("<I", 36 + len(pcm)) + b"WAVE" + b"fmt " + struct.pack(
            "<IHHIIHH", 16, fmt_tag, channels, rate, rate * block, block, bits_v) + b"data" + struct.pack("<I", len(pcm))
        return hdr + pcm, channels, rate, len(pcm) / float(rate * block)
    finally:
        lib.FMOD_System_Release(system)

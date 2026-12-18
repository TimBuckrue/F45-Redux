"""The showcase reel's GIF and animated WebP from the frames the developer build renders (src\\AutotestReel.cs:
-f45-stage reel writes <pictures>\\reel\\shot<N>_<frame>.png at 1920x1080 and reel.txt).

    python tools\\dev\\make_reel.py <frames folder> [--out <folder>] [--fps 24] [--gif-mb 15] [--webp-mb 25] [--webp-width W --webp-q Q]

Needs ffmpeg (with libwebp_anim) and gifsicle, the two the project's clips were made with (FFMPEG and GIFSICLE in the
environment, else on PATH, else their usual install folders). Standard library only.

GIF: one palette for the whole reel (256 colors, from every frame), ordered (Bayer) dithering, which does not crawl
from frame to frame the way error diffusion does, then gifsicle -O3 with lossy LZW. The settings step down GIF_LADDER
(800 wide at 20 fps down to 480 wide at 12 fps, with more lossy compression at each step) until the file is at most
--gif-mb. A reel is a moving camera over foliage, the hardest case for GIF: a test on 17.5 s of panned 1080p frames of
the level gave 49 MB at 800/20 fps and 21 MB at 640/15 fps.
WebP: lossy, at the frames' rate, as the README's clips are made (libwebp_anim), stepping down WEBP_LADDER (1280 wide
quality 80 down to 640 wide) until at most --webp-mb, or one file at --webp-width and --webp-q.
"""
import argparse
import glob
import os
import re
import shutil
import subprocess
import sys
import tempfile


def find(name, env, guesses):
    p = os.environ.get(env)
    if p and os.path.isfile(p):
        return p
    p = shutil.which(name)
    if p:
        return p
    for g in guesses:
        hits = sorted(glob.glob(g))
        if hits:
            return hits[-1]
    return None


LOCAL = os.environ.get("LOCALAPPDATA", "")
FFMPEG = find("ffmpeg", "FFMPEG", [os.path.join(LOCAL, "Microsoft", "WinGet", "Packages", "Gyan.FFmpeg*", "ffmpeg-*", "bin", "ffmpeg.exe")])
GIFSICLE = find("gifsicle", "GIFSICLE", [r"C:\Program Files\gifsicle\gifsicle.exe", r"C:\Program Files (x86)\gifsicle\gifsicle.exe"])

GIF_LADDER = [(800, 20, 80), (720, 20, 100), (640, 15, 120), (560, 15, 140), (480, 15, 160), (480, 12, 200)]   # width, fps, lossy
WEBP_LADDER = [(1280, 80), (960, 75), (800, 70), (640, 70)]                                       # width, quality


def frames_of(folder):
    """the frames in reel order: shot by shot, frame by frame"""
    out = []
    for p in glob.glob(os.path.join(folder, "shot*_*.png")):
        m = re.match(r"shot(\d+)_(\d+)\.png$", os.path.basename(p))
        if m:
            out.append((int(m.group(1)), int(m.group(2)), p))
    out.sort()
    return [p for _, _, p in out]


def concat_list(frames, fps, path):
    """an ffconcat list: every frame shown 1/fps s (the last one listed twice, as the format needs)"""
    with open(path, "w", encoding="utf-8") as f:
        f.write("ffconcat version 1.0\n")
        for p in frames + frames[-1:]:
            f.write("file '" + p.replace("\\", "/").replace("'", "'\\''") + "'\n")
            f.write(f"duration {1.0 / fps:.6f}\n")


def run(cmd):
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode:
        sys.exit("failed: " + " ".join(cmd[:3]) + " ...\n" + r.stderr[-1500:])


def main():
    ap = argparse.ArgumentParser(description="the showcase reel's GIF and WebP")
    ap.add_argument("frames")
    ap.add_argument("--out", default=None, help="where the two files go (default: the frames folder)")
    ap.add_argument("--fps", type=float, default=24, help="the frames' rate (what -f45-reel-fps rendered, default 24)")
    ap.add_argument("--gif-mb", type=float, default=15)
    ap.add_argument("--webp-mb", type=float, default=25, help="the WebP steps down its ladder until at most this")
    ap.add_argument("--webp-width", type=int, default=0, help="one WebP at this width and --webp-q instead of the ladder")
    ap.add_argument("--webp-q", type=int, default=80)
    ap.add_argument("--name", default="f45redux-reel")
    a = ap.parse_args()
    missing = [n for n, p in (("ffmpeg", FFMPEG), ("gifsicle", GIFSICLE)) if not p]
    if missing:
        sys.exit("not found: " + ", ".join(missing) + ". Set FFMPEG or GIFSICLE to the program's path.")
    frames = frames_of(a.frames)
    if not frames:
        sys.exit(f"no shot<N>_<frame>.png in {a.frames}")
    out = a.out or a.frames
    os.makedirs(out, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="f45_reel_")
    try:
        lst = os.path.join(tmp, "frames.ffconcat")
        concat_list(frames, a.fps, lst)
        src = [FFMPEG, "-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", lst]
        seconds = len(frames) / a.fps
        print(f"{len(frames)} frames, {seconds:.1f} s at {a.fps:g} fps", flush=True)

        webp = os.path.join(out, a.name + ".webp")
        steps = [(a.webp_width, a.webp_q)] if a.webp_width else WEBP_LADDER
        for width, q in steps:
            run(src + ["-vf", f"scale={width}:-2:flags=lanczos,setsar=1", "-c:v", "libwebp_anim", "-lossless", "0",
                       "-q:v", str(q), "-compression_level", "4", "-loop", "0", webp])
            mb = os.path.getsize(webp) / 1048576
            print(f"WebP try: {width} wide, {a.fps:g} fps, quality {q}: {mb:.1f} MB", flush=True)
            if mb <= a.webp_mb:
                break
        print(f"WebP: {width} wide, {a.fps:g} fps, quality {q}: {mb:.1f} MB{'' if mb <= a.webp_mb else f' (still over {a.webp_mb:g} MB)'} -> {webp}", flush=True)

        gif = os.path.join(out, a.name + ".gif")
        chosen = None
        for width, fps, lossy in GIF_LADDER:
            rate = fps or a.fps
            raw = os.path.join(tmp, "raw.gif")
            graph = (f"fps={rate:g},scale={width}:-2:flags=lanczos,setsar=1,split[a][b];"
                     "[a]palettegen=max_colors=256:stats_mode=full[p];[b][p]paletteuse=dither=bayer:bayer_scale=3:diff_mode=rectangle")
            run(src + ["-filter_complex", graph, "-loop", "0", raw])
            run([GIFSICLE, "-O3", f"--lossy={lossy}", raw, "-o", gif])
            mb = os.path.getsize(gif) / 1048576
            chosen = (width, rate, lossy, mb)
            print(f"GIF try: {width} wide, {rate:g} fps, lossy {lossy}: {mb:.1f} MB", flush=True)
            if mb <= a.gif_mb:
                break
        width, rate, lossy, mb = chosen
        note = "" if mb <= a.gif_mb else f" (still over {a.gif_mb:g} MB at the last step)"
        print(f"GIF: {width} wide, {rate:g} fps, one 256-color palette, Bayer dithering, gifsicle lossy {lossy}: {mb:.1f} MB{note} -> {gif}")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()

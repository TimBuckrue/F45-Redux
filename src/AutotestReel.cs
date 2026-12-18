// 4.3.1: a showcase reel of Friendly 45 (developer build only), in the manner of a loading-screen flythrough: one slow
// move per point of interest, two to three seconds each, a hard cut between them. Started with the day self-test's
// arguments plus
//   -f45-stage reel          render every shot, then quit
//   -f45-reel-shot N         render only shot N (1-based)
//   -f45-reel-fps N          frames per second of the reel (default 24); the game's clock advances exactly 1/N s per
//                            frame (Time.captureDeltaTime), so wind and motion are even however long a frame takes
//   -f45-reel-ss N           supersampling (default 2: each frame rendered at 3840x2160, reduced in linear color)
// Frames go to <pictures>\reel\shot<N>_<frame>.png at 1920x1080, with reel.txt beside them (each shot's subject, move,
// lens, aperture, and focus). tools\dev\make_reel.py makes the GIF and the animated WebP from that folder.
//
// The points of interest, from the level's own objects (each is skipped, with a line, when it is not there):
//   1 the range          wide establishing shot from above and behind the firing line, a slow sideways dolly
//   2 the Vendo          LevelBuilder.Vendo, a slow orbit around its screen side
//   3 the clay pots      the largest cluster of the level's clay pots (F45Shatter, ClayPot*), a slow push in
//   4 the steel          the red square (SteelPlate_LargeSquare) and the plates hanging beside it, a slow orbit
//   5 the Thing Flinger  F45Flinger.Current, the clay thrower on its pad, a slow orbit
//   6 the table          the largest cluster of the vault items the level lays out (VaultItems.Spawned), a slow orbit
//   7 down the range     from the firing line toward the hills, a slow rise, easing out
// Depth of field (the reel only): URP's own Depth of Field in Bokeh mode on a global volume of the camera's volume
// layer, from a real lens per shot (focal length in mm on URP's 24 mm frame height, which also sets the field of view;
// aperture as an f-number), focused on the subject at every frame. The quality is the still's (AutotestShot.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Footlong;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    public partial class Autotest
    {
        static bool _reel;
        static int _reelOnly, _reelFps = 24, _reelSs = 2;

        static void ReadReelArgs()
        {
            _reel = Arg("-f45-stage") == "reel";
            if (!_reel) return;
            if (int.TryParse(Arg("-f45-reel-shot") ?? "", out var n) && n > 0) _reelOnly = n;
            if (int.TryParse(Arg("-f45-reel-fps") ?? "", out var f)) _reelFps = Mathf.Clamp(f, 10, 60);
            if (int.TryParse(Arg("-f45-reel-ss") ?? "", out var s)) _reelSs = Mathf.Clamp(s, 1, 3);
        }

        sealed class ReelShot
        {
            public string Name, What, Move;
            public Vector3 Subject;
            public Func<float, Vector3> Path;       // the camera's position over the shot, 0 to 1
            public float U = 1f / 3f, V = 0.45f;    // where the subject sits on screen
            public float FocalMm = 50f, FStop = 2.8f, Seconds = 2.5f;
            public bool EaseIn, EaseOut;
        }

        static Vector3 Center(IEnumerable<Vector3> pts) { var l = pts.ToList(); var c = Vector3.zero; foreach (var p in l) c += p; return l.Count > 0 ? c / l.Count : c; }

        /// <summary>the densest group: the point with the most others within r, and the mean of those</summary>
        static (Vector3 c, int n) Cluster(List<Vector3> pts, float r, Vector3 near)
        {
            if (pts.Count == 0) return (Vector3.zero, 0);
            var best = pts.OrderByDescending(p => pts.Count(q => Vector3.Distance(p, q) <= r)).ThenBy(p => Vector3.Distance(p, near)).First();
            var grp = pts.Where(q => Vector3.Distance(best, q) <= r).ToList();
            return (Center(grp), grp.Count);
        }

        /// <summary>a horizontal direction from the subject, turned by deg about the vertical</summary>
        static Vector3 Turn(Vector3 dir, float deg) => Quaternion.Euler(0f, deg, 0f) * Vector3.ProjectOnPlane(dir, Vector3.up).normalized;

        /// <summary>an orbit of arc degrees around the subject at radius and height above the subject's ground, starting
        /// from direction dir (from the subject toward the camera)</summary>
        static Func<float, Vector3> Orbit(Vector3 subject, Vector3 dir, float radius, float height, float arc, float ground) =>
            t => { var d = Turn(dir, -arc * 0.5f + arc * t); var p = subject + d * radius; p.y = ground + height; return p; };

        bool PathFree(Func<float, Vector3> path, Vector3 subject, Transform own)
        {
            for (int i = 0; i <= 20; i++)
            {
                var p = path(i / 20f);
                if (Physics.CheckSphere(p, 0.3f, ~0, QueryTriggerInteraction.Ignore)) return false;
                foreach (var h in Physics.RaycastAll(p, (subject - p).normalized, Mathf.Max(0f, Vector3.Distance(p, subject) - 0.6f), ~0, QueryTriggerInteraction.Ignore))
                    if (own == null || !h.collider.transform.IsChildOf(own)) return false;
            }
            return true;
        }

        float GroundAt(LevelBuilder b, Vector3 p) => b.GroundBelow(new Vector3(p.x, p.y + 3f, p.z), out var y) ? y : p.y;

        /// <summary>an orbit around the subject that keeps the camera clear of everything and the subject in sight: the
        /// preferred side first, then turned and widened step by step</summary>
        Func<float, Vector3> FreeOrbit(LevelBuilder b, Vector3 subject, Vector3 dir, float radius, float height, float arc, Transform own, out string note)
        {
            foreach (var widen in new[] { 1f, 1.25f, 1.5f })
                foreach (var turn in new[] { 0f, 20f, -20f, 40f, -40f, 60f, -60f, 90f, -90f })
                {
                    var d = Turn(dir, turn);
                    float ground = GroundAt(b, subject + d * radius * widen);
                    var path = Orbit(subject, d, radius * widen, height, arc, ground);
                    if (PathFree(path, subject, own)) { note = $"orbit {arc:0} degrees at {radius * widen:0.0} m, {height:0.0} m up, turned {turn:0} degrees from the preferred side"; return path; }
                }
            note = "no free orbit found: the preferred one is used";
            return Orbit(subject, dir, radius, height, arc, GroundAt(b, subject + Turn(dir, 0f) * radius));
        }

        List<ReelShot> ReelShots(LevelBuilder b)
        {
            var shots = new List<ReelShot>();
            var sp = b.SpawnPos;
            var range = TargetCenter(b, sp);
            var down = Vector3.ProjectOnPlane(range - sp, Vector3.up).normalized;
            if (down.sqrMagnitude < 0.5f) down = Vector3.forward;
            var right = Vector3.Cross(Vector3.up, down);
            // 1 the range: wide, from above and behind the firing line, a slow sideways dolly
            {
                var a = sp - down * 6f + Vector3.up * 3.4f - right * 1.2f; var c = sp - down * 6f + Vector3.up * 3.6f + right * 1.2f;
                shots.Add(new ReelShot { Name = "range", What = "the range from behind the firing line", Move = "a sideways dolly of 2.4 m", Subject = range,
                                         Path = t => Vector3.Lerp(a, c, t), U = 0.5f, V = 0.5f, FocalMm = 24f, FStop = 8f, Seconds = 3f, EaseIn = true });
            }
            // 2 the Vendo
            if (b.Vendo != null)
            {
                var vb = BoundsOf(b.Vendo);
                var subj = vb.center + Vector3.up * 0.15f;
                var path = FreeOrbit(b, subj, sp - subj, 2.6f, 1.5f, 12f, b.Vendo.transform, out var note);
                shots.Add(new ReelShot { Name = "vendo", What = $"the Vendo ({b.Vendo.name})", Move = note, Subject = subj, Path = path, U = 1f / 3f, V = 0.5f, FocalMm = 50f, FStop = 2.8f });
            }
            else Log("reel: no Vendo, its shot is left out");
            // 3 the clay pots
            {
                var pots = b.Shatters.Where(x => x != null && x.Info != null && x.Info.body != null && x.Info.body.Contains("ClayPot") && x.gameObject.activeInHierarchy).Select(x => x.transform.position).ToList();
                var (c, n) = Cluster(pots, 1.3f, sp);
                if (n >= 2)
                {
                    var subj = c + Vector3.up * 0.25f;
                    var dir = Turn(sp - subj, 25f);
                    float ground = GroundAt(b, subj);
                    var p0 = subj + dir * 2.4f; p0.y = ground + 1.15f;
                    var p1 = subj + dir * 1.8f; p1.y = ground + 1.05f;
                    shots.Add(new ReelShot { Name = "pots", What = $"{n} clay pots on their stumps", Move = "a push in from 2.4 m to 1.8 m", Subject = subj, Path = t => Vector3.Lerp(p0, p1, t), U = 2f / 3f, V = 0.42f, FocalMm = 50f, FStop = 2f });
                }
                else Log($"reel: {pots.Count} clay pots, no group of two: their shot is left out");
            }
            // 4 the steel: the red square and the plates beside it
            {
                var red = RedTarget(b, out _);
                if (red != null)
                {
                    var rr = red.GetComponent<Renderer>();
                    var T = rr != null ? rr.bounds.center : red.position;
                    var plates = (Plugin.Scene.points.targets ?? new List<TargetPoint>()).Select(x => Env.V3(x.pos)).Where(p => Vector3.Distance(p, T) < 4f).ToList();
                    plates.Add(T);
                    var subj = Center(plates) + Vector3.up * 0.2f;
                    var path = FreeOrbit(b, subj, sp - subj, 6f, 1.55f, 8f, red.parent != null && red.parent.parent != null ? red.parent.parent : red.parent, out var note);
                    shots.Add(new ReelShot { Name = "steel", What = $"the red square and {plates.Count - 1} steel plates near it", Move = note, Subject = subj, Path = path, U = 1f / 3f, V = 0.45f, FocalMm = 85f, FStop = 4f });
                }
                else Log("reel: no red target, the steel shot is left out");
            }
            // 5 the Thing Flinger
            if (F45Flinger.Current != null)
            {
                var fb = BoundsOf(F45Flinger.Current.gameObject);
                var subj = fb.center;
                var path = FreeOrbit(b, subj, sp - subj, 2.6f, 1.4f, 12f, F45Flinger.Current.transform, out var note);
                shots.Add(new ReelShot { Name = "flinger", What = "H3VR's clay thrower on its pad", Move = note, Subject = subj, Path = path, U = 2f / 3f, V = 0.45f, FocalMm = 50f, FStop = 2.8f });
            }
            else Log("reel: no Thing Flinger in the level, its shot is left out");
            // 6 the table with the vault items
            {
                var items = VaultItems.Spawned.Where(x => x != null && x.activeInHierarchy).Select(x => x.transform.position).ToList();
                var (c, n) = Cluster(items, 1.5f, sp);
                if (n >= 2)
                {
                    var subj = c + Vector3.up * 0.05f;
                    var path = FreeOrbit(b, subj, sp - subj, 1.7f, 1.45f, 10f, null, out var note);
                    shots.Add(new ReelShot { Name = "table", What = $"the table with {n} of the vault's guns and magazines", Move = note, Subject = subj, Path = path, U = 1f / 3f, V = 0.42f, FocalMm = 50f, FStop = 2.8f });
                }
                else Log($"reel: {items.Count} vault items, no table of two: the table shot is left out");
            }
            // 7 down the range: from the firing line toward the hills, a slow rise, easing out
            {
                var subj = sp + down * 60f + Vector3.up * 6f;
                var a = sp + Vector3.up * 1.55f - down * 0.5f; var c = sp + Vector3.up * 1.95f - down * 0.3f;
                shots.Add(new ReelShot { Name = "downrange", What = "down the range to the hills", Move = "a rise of 0.4 m", Subject = subj, Path = t => Vector3.Lerp(a, c, t), U = 0.5f, V = 0.5f, FocalMm = 35f, FStop = 8f, Seconds = 3f, EaseOut = true });
            }
            return shots;
        }

        IEnumerator ReelRun(LevelBuilder b)
        {
            string dir = Path.Combine(_out, "reel");
            Directory.CreateDirectory(dir);
            var shots = ReelShots(b);
            var notes = new List<string>();
            var cam = ShotCamera(b, 2, out var data);
            data.renderPostProcessing = true;          // the depth of field is a post-processing effect
            // depth of field: a global volume on the camera's volume layer, above the level's own (priority 9)
            int layer = 30;
            for (int i = 0; i < 32; i++) if ((data.volumeLayerMask.value & (1 << i)) != 0) { layer = i; break; }
            var vgo = new GameObject("F45 reel depth of field") { layer = layer };
            var vol = vgo.AddComponent<UnityEngine.Rendering.Volume>();
            vol.isGlobal = true;
            vol.priority = 50;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var dof = profile.Add<DepthOfField>(true);
            dof.mode.Override(DepthOfFieldMode.Bokeh);
            dof.bladeCount.Override(7);
            dof.bladeCurvature.Override(1f);
            dof.bladeRotation.Override(0f);
            vol.sharedProfile = profile;
            var sq = QualityOn(b);
            notes.Add("quality: " + sq.Line + $"; frames {OutW / 2}x{OutH / 2}, rendered at {OutW / 2 * _reelSs}x{OutH / 2 * _reelSs} with MSAA 2x and reduced in linear color; {_reelFps} frames per second of game time");
            Time.captureDeltaTime = 1f / _reelFps;
            int W = OutW / 2 * _reelSs, H = OutH / 2 * _reelSs;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 reel", antiAliasing = 2 };
            rt.Create();
            cam.targetTexture = rt;
            cam.aspect = W / (float)H;
            cam.enabled = true;
            var read = new Texture2D(W, H, TextureFormat.RGBA32, false);
            int saved = 0;
            try
            {
                yield return new WaitForSecondsRealtime(6f);        // the new shadow map, streaming, wind
                for (int si = 0; si < shots.Count; si++)
                {
                    if (_reelOnly > 0 && si + 1 != _reelOnly) continue;
                    var s = shots[si];
                    int frames = Mathf.Max(2, Mathf.RoundToInt(s.Seconds * _reelFps));
                    float vfov = 2f * Mathf.Atan(12f / s.FocalMm) * Mathf.Rad2Deg;   // URP's 24 mm frame height
                    cam.fieldOfView = vfov;
                    dof.focalLength.Override(s.FocalMm);
                    dof.aperture.Override(s.FStop);
                    float d0 = Vector3.Distance(s.Path(0f), s.Subject), d1 = Vector3.Distance(s.Path(1f), s.Subject);
                    // the blur of something far behind the subject, as a share of the frame's height (thin lens: CoC =
                    // f^2 / (N (s - f)) for a point at infinity)
                    float f = s.FocalMm / 1000f, coc = f * f / (s.FStop * Mathf.Max(0.01f, d0 - f)), px = coc / 0.024f * 1080f;
                    string line = $"shot {si + 1} {s.Name}: {s.What}; {s.Move}; {s.FocalMm:0} mm (vertical field of view {vfov:0.0} degrees), f/{s.FStop:0.0}, focus {d0:0.0} to {d1:0.0} m on the subject; " +
                                  $"background at infinity blurred about {px:0} px across at 1080p; {frames} frames ({s.Seconds:0.0} s); subject at x {s.U:0.00}, y {s.V:0.00}{(s.EaseIn ? "; eases in" : "")}{(s.EaseOut ? "; eases out" : "")}";
                    Log("reel: " + line);
                    notes.Add(line);
                    // warm-up frames at the first pose (not saved: the cut lands on a settled frame)
                    for (int w = -3; w < frames; w++)
                    {
                        float t = Mathf.Clamp01(w / (float)(frames - 1));
                        if (s.EaseIn) t = EaseInT(t);             // the reel's first shot starts slowly
                        if (s.EaseOut) t = 1f - EaseInT(1f - t);  // its last one comes to rest
                        var p = s.Path(t);
                        Aim(cam, p, s.Subject, s.U, s.V);
                        dof.focusDistance.Override(Vector3.Distance(p, s.Subject));
                        yield return new WaitForEndOfFrame();
                        if (w < 0) continue;
                        var prev = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = rt;
                            read.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                            read.Apply(false);
                            var o = Reduce(read.GetPixels32(), W, H, _reelSs, out int ow, out int oh);
                            File.WriteAllBytes(Path.Combine(dir, $"shot{si + 1}_{w:000}.png"), Png(o, ow, oh));
                            saved++;
                        }
                        finally { RenderTexture.active = prev; }
                    }
                }
            }
            finally
            {
                Time.captureDeltaTime = 0f;
                cam.targetTexture = null;
                Destroy(cam.gameObject); rt.Release(); Destroy(rt); Destroy(read);
                Destroy(vgo); Destroy(profile);
                QualityOff(b, sq);
                try { File.WriteAllLines(Path.Combine(dir, "reel.txt"), notes.ToArray()); } catch (Exception) { }
            }
            Check("reel: frames saved", saved > 0, $"{saved} frames of {shots.Count} shot(s) in {dir}" + (_reelOnly > 0 ? $" (only shot {_reelOnly})" : ""));
        }

        /// <summary>the first shot's start: slow at first, then at the steady speed the next shots keep (a quadratic
        /// ease into a line, joined smoothly at a third of the shot)</summary>
        static float EaseInT(float t)
        {
            const float k = 1f / 3f;      // the eased part
            // f(t) = a t^2 on [0, k], then the line through f(k) with slope 2ak; ends at f(1) = 1
            float a = 1f / (k * k + 2f * k * (1f - k));
            return t <= k ? a * t * t : a * k * k + 2f * a * k * (t - k);
        }
    }
}

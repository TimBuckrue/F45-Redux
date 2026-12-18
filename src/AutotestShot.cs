// 4.3.1: a one-time screenshot of Friendly 45 (developer build only), started with the day self-test's arguments plus
//   -f45-stage shot                 load the day level, render six framings, save them, quit
//   -f45-shot-pos x,y,z             with -f45-shot-look x,y,z: render this one pose instead (world meters)
//   -f45-shot-look x,y,z
//   -f45-shot-fov N                 vertical field of view in degrees (default 38, about a 35 mm lens on a 16:9 frame)
//   -f45-shot-ss N                  supersampling: the camera renders N x 3840 by N x 2160 (default 2; 1 to 4)
//   -f45-shot-msaa N                the render's MSAA samples (default 2, the samples the self-test's pictures use)
//
// The framing: the Vendo (LevelBuilder.Vendo) in the left third, whole, and the red steel square on the wooden stand down
// the range ("SteelPlate_LargeSquare (1)", the level's only red target in the day level besides the Vault's gong 166 m
// up the hill: material mtl_TargetMetalRed) at two thirds from the left edge, a little under the middle. Each candidate
// stands behind and beside the Vendo (its distance back along the line from the Vendo to the target, and its height
// above the ground, are the candidate's), the side offset is searched so the Vendo spans the left third without being
// cut, and the yaw and pitch are solved so the target lands where asked. Each candidate's pose goes into its file name's
// line in F45_shot_poses.txt, ready to pass back with -f45-shot-pos, -f45-shot-look, and -f45-shot-fov.
//
// The quality, for the shot only and put back after: the mod's sun shadows (Shading.cs) with a shadow map as large as
// the GPU allows (up to 16384 square, four 8192 cascades), 600 m of shadow distance with splits at 12, 45, and 160 m,
// the depth and normal bias in texels of each cascade as the level has them (so they scale with the finer texels),
// LOD bias 1000 (every LOD group at its most detailed model), no texture mip limit and no mip streaming, anisotropic
// filtering forced at 16x, and the render supersampled (default 7680x4320 with MSAA 2x) then reduced in linear color to
// 3840x2160 and again to 1920x1080 (each pixel the average of 2x2, in linear light, then to sRGB). The level's own
// post-processing, sky, sun, and fog are as in play; the player's body and hands are hidden.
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
        static bool _shot;
        static Vector3? _shotPos, _shotLook;
        static float _shotFov = 38f;
        static int _shotSs = 2, _shotMsaa = 2;

        static void ReadShotArgs()
        {
            _shot = Arg("-f45-stage") == "shot";
            ReadReelArgs();
            if (_reel && _variant != "day") _variant = "day";
            if (!_shot) return;
            _shotPos = V3Arg("-f45-shot-pos");
            _shotLook = V3Arg("-f45-shot-look");
            if (float.TryParse(Arg("-f45-shot-fov") ?? "", NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 5f && f < 120f) _shotFov = f;
            if (int.TryParse(Arg("-f45-shot-ss") ?? "", out var ss)) _shotSs = Mathf.Clamp(ss, 1, 4);
            if (int.TryParse(Arg("-f45-shot-msaa") ?? "", out var ms)) _shotMsaa = ms >= 8 ? 8 : ms >= 4 ? 4 : ms >= 2 ? 2 : 1;
            if (_variant != "day") _variant = "day";
        }

        static Vector3? V3Arg(string name)
        {
            var s = Arg(name);
            if (s == null) return null;
            var p = s.Split(',');
            if (p.Length != 3) return null;
            var v = new float[3];
            for (int i = 0; i < 3; i++) if (!float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
            return new Vector3(v[0], v[1], v[2]);
        }

        static string F3(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:0.###},{1:0.###},{2:0.###}", v.x, v.y, v.z);

        const int OutW = 3840, OutH = 2160;

        /// <summary>the red target: a red-material renderer of the level named SteelPlate_LargeSquare, else any red steel
        /// plate in the level nearest the range's middle distance</summary>
        Transform RedTarget(LevelBuilder b, out string why)
        {
            var reds = new List<Renderer>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                var m = r.sharedMaterial;
                if (m == null) continue;
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
                bool red = c.r > 0.45f && c.g < 0.2f && c.b < 0.2f;
                if (r.gameObject.scene != b.gameObject.scene) continue;
                if (red || m.name.IndexOf("Red", StringComparison.OrdinalIgnoreCase) >= 0 && r.name.StartsWith("SteelPlate")) reds.Add(r);
            }
            var sq = reds.FirstOrDefault(r => r.name.StartsWith("SteelPlate_LargeSquare"));
            var all = string.Join(", ", reds.Select(r => $"{r.name} at {F3(r.bounds.center)} ({r.sharedMaterial.name})").ToArray());
            if (sq != null) { why = $"{sq.name} at {F3(sq.bounds.center)}, material {sq.sharedMaterial.name}; red renderers in the level: {all}"; return sq.transform; }
            var sp = b.SpawnPos;
            var pick = reds.OrderBy(r => Mathf.Abs(Vector3.Distance(r.bounds.center, sp) - 10f)).FirstOrDefault();
            why = pick != null ? $"no SteelPlate_LargeSquare; took {pick.name} at {F3(pick.bounds.center)}; red renderers: {all}" : "no red renderer in the level";
            return pick != null ? pick.transform : null;
        }

        static Bounds BoundsOf(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled && !(r is ParticleSystemRenderer)).ToList();
            if (rs.Count == 0) return new Bounds(go.transform.position, Vector3.one);
            var bb = rs[0].bounds;
            foreach (var r in rs.Skip(1)) bb.Encapsulate(r.bounds);
            return bb;
        }

        /// <summary>turns cam at pos so that the point lands at viewport (u, v), with no roll</summary>
        static void Aim(Camera cam, Vector3 pos, Vector3 point, float u, float v)
        {
            cam.transform.position = pos;
            var d = point - pos;
            float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, pitch = -Mathf.Asin(Mathf.Clamp(d.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            float hfov = Camera.VerticalToHorizontalFieldOfView(cam.fieldOfView, cam.aspect);
            for (int i = 0; i < 40; i++)
            {
                cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                var vp = cam.WorldToViewportPoint(point);
                if (Mathf.Abs(vp.x - u) < 1e-4f && Mathf.Abs(vp.y - v) < 1e-4f) break;
                yaw += (vp.x - u) * hfov * 0.9f;
                pitch -= (vp.y - v) * cam.fieldOfView * 0.9f;
            }
        }

        /// <summary>where the box lands on screen: its corners' viewport rectangle</summary>
        static Rect Span(Camera cam, Bounds bb)
        {
            float x0 = 9, y0 = 9, x1 = -9, y1 = -9;
            for (int i = 0; i < 8; i++)
            {
                var c = bb.center + Vector3.Scale(bb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                var vp = cam.WorldToViewportPoint(c);
                if (vp.z <= 0) return new Rect(-9, -9, 0, 0);
                x0 = Mathf.Min(x0, vp.x); y0 = Mathf.Min(y0, vp.y); x1 = Mathf.Max(x1, vp.x); y1 = Mathf.Max(y1, vp.y);
            }
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        bool Clear(LevelBuilder b, Vector3 from, Vector3 to, Transform target)
        {
            foreach (var h in Physics.RaycastAll(from, (to - from).normalized, Vector3.Distance(from, to) - 0.3f, ~0, QueryTriggerInteraction.Ignore))
                if (target == null || !h.collider.transform.IsChildOf(target.parent ?? target)) return false;
            return true;
        }

        struct Framing { public string Name; public Vector3 Pos, Look; public float Back, Side, Height; public Rect Vendo; public bool Seen; }

        IEnumerator ShotRun(LevelBuilder b)
        {
            Directory.CreateDirectory(_out);
            var lines = new List<string>();
            // ---- the two objects
            var tgt = RedTarget(b, out var tWhy);
            Log("screenshot: the red target: " + tWhy);
            if (b.Vendo == null || tgt == null) { Check("screenshot: the Vendo and the red target found", false, $"Vendo {(b.Vendo != null)}, target {(tgt != null)}"); yield break; }
            var vb = BoundsOf(b.Vendo);
            var tr = tgt.GetComponent<Renderer>();
            Vector3 T = tr != null ? tr.bounds.center : tgt.position;
            Log($"screenshot: the Vendo '{b.Vendo.name}' box center {F3(vb.center)} size {F3(vb.size)}; the target at {F3(T)}, {Vector3.Distance(vb.center, T):F1} m from the Vendo");

            // ---- the camera
            const float tu = 2f / 3f, tv = 0.42f;
            var cam = ShotCamera(b, _shotMsaa, out var data);
            var go = cam.gameObject;

            // ---- the framings
            var framings = new List<Framing>();
            if (_shotPos.HasValue && _shotLook.HasValue)
            {
                cam.transform.position = _shotPos.Value;
                cam.transform.rotation = Quaternion.LookRotation(_shotLook.Value - _shotPos.Value, Vector3.up);
                framings.Add(new Framing { Name = "custom", Pos = _shotPos.Value, Look = _shotLook.Value, Vendo = Span(cam, vb), Seen = Clear(b, _shotPos.Value, T, tgt) });
            }
            else
            {
                var vbase = new Vector3(vb.center.x, vb.min.y, vb.center.z);
                var D = Vector3.ProjectOnPlane(T - vbase, Vector3.up).normalized;
                var S = Vector3.Cross(Vector3.up, D);          // to the right, looking down the range
                var backs = new[] { 1.6f, 2.4f, 3.2f };
                var heights = new[] { 1.65f, 1.85f };
                int idx = 0;
                foreach (var back in backs)
                    foreach (var height in heights)
                    {
                        idx++;
                        Framing best = default; float bestScore = float.MaxValue; bool any = false;
                        for (float side = 0.3f; side <= 3.01f; side += 0.1f)
                        {
                            var p = vbase - D * back + S * side;
                            float ground = p.y;
                            if (b.GroundBelow(p + Vector3.up * 2f, out var gy)) ground = gy;
                            p.y = ground + height;
                            if (Physics.CheckSphere(p, 0.25f, ~0, QueryTriggerInteraction.Ignore)) continue;
                            cam.fieldOfView = _shotFov;
                            Aim(cam, p, T, tu, tv);
                            var span = Span(cam, vb);
                            bool whole = span.xMin >= 0.02f && span.yMin >= 0.0f && span.yMax <= 0.98f;
                            bool seen = Clear(b, p, T, tgt);
                            // the Vendo over the left third: its right edge near a third of the width, its left edge inside
                            float score = Mathf.Abs(span.xMax - 0.36f) + (whole ? 0f : 10f) + (seen ? 0f : 5f);
                            if (score < bestScore)
                            {
                                bestScore = score; any = true;
                                best = new Framing { Name = idx.ToString(), Pos = p, Look = p + cam.transform.forward * 20f, Back = back, Side = side, Height = height, Vendo = span, Seen = seen };
                            }
                        }
                        if (any) framings.Add(best);
                        else Log($"screenshot: candidate {idx} (back {back} m, height {height} m): no free spot beside the Vendo");
                    }
            }
            Check("screenshot: framings found", framings.Count > 0, $"{framings.Count}");
            if (framings.Count == 0) { Destroy(go); yield break; }

            // ---- the one-time quality
            var sq = QualityOn(b);
            string shading = sq.Shading;
            string qline = sq.Line + $"; render {OutW * _shotSs}x{OutH * _shotSs} with MSAA {_shotMsaa}x, reduced in linear color to {OutW}x{OutH} and {OutW / 2}x{OutH / 2}; " +
                           $"post-processing {(data.renderPostProcessing ? "the level's" : "off")}, anti-aliasing {data.antialiasing}; field of view {_shotFov} degrees vertical";
            Log("screenshot quality: " + qline);
            lines.Add("quality: " + qline);
            lines.Add("red target: " + tWhy);
            // ---- settle: wind, streaming, the new shadow map
            yield return new WaitForSecondsRealtime(8f);

            int W = OutW * _shotSs, H = OutH * _shotSs;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 screenshot", antiAliasing = _shotMsaa };
            rt.Create();
            cam.targetTexture = rt;
            cam.enabled = true;
            var read = new Texture2D(W, H, TextureFormat.RGBA32, false);
            try
            {
                foreach (var f in framings)
                {
                    cam.transform.position = f.Pos;
                    cam.transform.rotation = Quaternion.LookRotation(f.Look - f.Pos, Vector3.up);
                    cam.fieldOfView = _shotFov;
                    for (int i = 0; i < 4; i++) yield return new WaitForEndOfFrame();     // warm-up frames at the final settings
                    var tvp = cam.WorldToViewportPoint(T);
                    var prev = RenderTexture.active;
                    string err = null;
                    try
                    {
                        RenderTexture.active = rt;
                        read.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                        read.Apply(false);
                        var src = read.GetPixels32();
                        var k4 = Reduce(src, W, H, _shotSs, out int w4, out int h4);
                        File.WriteAllBytes(Path.Combine(_out, $"F45_shot_{f.Name}_4k.png"), Png(k4, w4, h4));
                        var k1 = Reduce(k4, w4, h4, 2, out int w1, out int h1);
                        File.WriteAllBytes(Path.Combine(_out, $"F45_shot_{f.Name}_1080p.png"), Png(k1, w1, h1));
                    }
                    catch (Exception e) { err = e.Message; }
                    finally { RenderTexture.active = prev; }
                    string pose = $"-f45-shot-pos {F3(f.Pos)} -f45-shot-look {F3(f.Look)} -f45-shot-fov {_shotFov.ToString(CultureInfo.InvariantCulture)}";
                    string line = $"F45_shot_{f.Name}: {pose}; back {f.Back:0.0} m, side {f.Side:0.0} m, height {f.Height:0.00} m; the Vendo spans x {f.Vendo.xMin:0.00} to {f.Vendo.xMax:0.00}, y {f.Vendo.yMin:0.00} to {f.Vendo.yMax:0.00} of the frame; " +
                                  $"the target at x {tvp.x:0.00}, y {tvp.y:0.00}, {(f.Seen ? "in sight" : "behind something")}";
                    lines.Add(line);
                    Check($"screenshot {f.Name} saved (4k and 1080p)", err == null, err ?? line);
                }
            }
            finally
            {
                cam.targetTexture = null;
                Destroy(go); rt.Release(); Destroy(rt); Destroy(read);
                QualityOff(b, sq);
            }
            try { File.WriteAllLines(Path.Combine(_out, "F45_shot_poses.txt"), lines.ToArray()); } catch (Exception) { }
            Log("screenshot: shading during the shot: " + shading);
        }

        /// <summary>a camera as the player's head sees (its layers, its post-processing and anti-aliasing), off until given
        /// a target, 16:9</summary>
        static Camera ShotCamera(LevelBuilder b, int msaa, out UniversalAdditionalCameraData data)
        {
            var go = new GameObject("F45 screenshot camera");
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.fieldOfView = _shotFov;
            cam.aspect = OutW / (float)OutH;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = Plugin.CfgDrawDistance.Value;
            cam.allowHDR = true;
            cam.allowMSAA = msaa > 1;
            cam.clearFlags = CameraClearFlags.Skybox;
            var head = b.HeadCamera;
            cam.cullingMask = head != null ? head.cullingMask : ~0;
            data = go.AddComponent<UniversalAdditionalCameraData>();
            var hd = head != null ? head.GetComponent<UniversalAdditionalCameraData>() : null;
            data.renderPostProcessing = hd != null ? hd.renderPostProcessing : true;
            if (hd != null) { data.volumeLayerMask = hd.volumeLayerMask; data.antialiasing = hd.antialiasing; data.antialiasingQuality = hd.antialiasingQuality; }
            data.renderShadows = false;
            return cam;
        }

        sealed class ShotQuality { public Restore Q; public List<Renderer> Hidden = new List<Renderer>(); public string Line, Shading; }

        /// <summary>the one-time quality (header), and the player hidden; QualityOff puts all of it back</summary>
        ShotQuality QualityOn(LevelBuilder b)
        {
            var s = new ShotQuality { Q = new Restore() };
            var q = s.Q;
            q.Save();
            int maxTex = SystemInfo.maxTextureSize;
            int map = 1;
            while (map * 2 <= Mathf.Min(16384, maxTex)) map *= 2;
            const float dist = 600f;
            F45Shading.ShotLevel = new F45Graphics.ShadowLevel { Name = "Screenshot", On = true, Resolution = "Screenshot", MapSize = map, Cascades = 4, Distance = dist };
            F45Shading.ShotSplit = new Vector3(12f / dist, 45f / dist, 160f / dist);
            var ultra = F45Graphics.ShadowLevels[0];
            try { F45Graphics.Apply(b, "screenshot"); s.Shading = F45Shading.Status; } catch (Exception e) { s.Shading = "failed: " + e.Message; }
            QualitySettings.lodBias = 1000f;
            QualitySettings.maximumLODLevel = 0;
            QualitySettings.globalTextureMipmapLimit = 0;
            try
            {
                if (TextureMipmapLimitGroups.HasGroup(F45Textures.Group))
                    QualitySettings.SetTextureMipmapLimitSettings(F45Textures.Group, new TextureMipmapLimitSettings { limitBias = 0, limitBiasMode = TextureMipmapLimitBiasMode.OverrideGlobalLimit });
            }
            catch (Exception e) { Log("screenshot: texture group: " + e.Message); }
            QualitySettings.streamingMipmapsActive = false;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            Texture.SetGlobalAnisotropicFilteringLimits(16, 16);
            var p0 = Singleton<Player>.I;
            if (p0 != null)
                foreach (var r in p0.GetComponentsInChildren<Renderer>(false)) if (r.enabled) { r.enabled = false; s.Hidden.Add(r); }
            foreach (var hnd in FindObjectsByType<InteractionHand>(FindObjectsSortMode.None))
                foreach (var r in hnd.GetComponentsInChildren<Renderer>(false)) if (r.enabled) { r.enabled = false; s.Hidden.Add(r); }
            s.Line = $"shadows: Ultra {ultra.MapSize} map ({ultra.MapSize / 2} per cascade), {ultra.Cascades} cascades, {ultra.Distance} m, splits {F45Graphics.Cascade4Split.x * ultra.Distance:F1}/{F45Graphics.Cascade4Split.y * ultra.Distance:F1}/{F45Graphics.Cascade4Split.z * ultra.Distance:F1} m; " +
                     $"now {map} map ({map / 2} per cascade; GPU's largest texture {maxTex}), 4 cascades, {dist} m, splits 12/45/160 m, bias {F45Graphics.DepthBiasTexels} and {F45Graphics.NormalBiasTexels} texels as the level ({F45Shading.Status}); " +
                     $"LOD bias {q.lodBias} -> 1000, max LOD level {q.maxLod} -> 0, texture mip limit {q.mipLimit} -> 0 (group {q.groupNote} -> 0), mip streaming {q.streaming} -> off, anisotropic {q.aniso} -> forced 16x; {s.Hidden.Count} player renderers hidden";
            return s;
        }

        static void QualityOff(LevelBuilder b, ShotQuality s)
        {
            foreach (var r in s.Hidden) if (r != null) r.enabled = true;
            F45Shading.ShotLevel = null;
            F45Shading.ShotSplit = null;
            s.Q.Put();
            try { F45Graphics.Apply(b, "screenshot over"); } catch (Exception) { }
        }

        sealed class Restore
        {
            public float lodBias; public int maxLod, mipLimit; public bool streaming; public AnisotropicFiltering aniso;
            public TextureMipmapLimitSettings group; public bool hasGroup; public string groupNote = "none";
            public void Save()
            {
                lodBias = QualitySettings.lodBias; maxLod = QualitySettings.maximumLODLevel; mipLimit = QualitySettings.globalTextureMipmapLimit;
                streaming = QualitySettings.streamingMipmapsActive; aniso = QualitySettings.anisotropicFiltering;
                try
                {
                    hasGroup = TextureMipmapLimitGroups.HasGroup(F45Textures.Group);
                    if (hasGroup) { group = QualitySettings.GetTextureMipmapLimitSettings(F45Textures.Group); groupNote = $"{F45Textures.Group} {group.limitBiasMode} {group.limitBias}"; }
                }
                catch (Exception) { hasGroup = false; }
            }
            public void Put()
            {
                QualitySettings.lodBias = lodBias; QualitySettings.maximumLODLevel = maxLod; QualitySettings.globalTextureMipmapLimit = mipLimit;
                QualitySettings.streamingMipmapsActive = streaming; QualitySettings.anisotropicFiltering = aniso;
                Texture.SetGlobalAnisotropicFilteringLimits(-1, -1);
                try { if (hasGroup) QualitySettings.SetTextureMipmapLimitSettings(F45Textures.Group, group); } catch (Exception) { }
            }
        }

        static float[] toLinear;

        /// <summary>each output pixel the average of its f x f source pixels in linear light, then back to sRGB; rows as
        /// Unity stores them (bottom first)</summary>
        static Color32[] Reduce(Color32[] src, int w, int h, int f, out int ow, out int oh)
        {
            if (toLinear == null) { toLinear = new float[256]; for (int i = 0; i < 256; i++) toLinear[i] = Mathf.GammaToLinearSpace(i / 255f); }
            ow = w / f; oh = h / f;
            if (f == 1) return src;
            var o = new Color32[ow * oh];
            float inv = 1f / (f * f);
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    float r = 0, g = 0, bl = 0;
                    for (int j = 0; j < f; j++)
                    {
                        int row = (y * f + j) * w + x * f;
                        for (int i = 0; i < f; i++) { var c = src[row + i]; r += toLinear[c.r]; g += toLinear[c.g]; bl += toLinear[c.b]; }
                    }
                    o[y * ow + x] = new Color32(Enc(r * inv), Enc(g * inv), Enc(bl * inv), 255);
                }
            return o;
        }

        static byte Enc(float lin) => (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(Mathf.Clamp01(lin)) * 255f), 0, 255);

        /// <summary>a PNG without alpha</summary>
        static byte[] Png(Color32[] px, int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGB24, false);
            try { t.SetPixels32(px); t.Apply(false); return t.EncodeToPNG(); }
            finally { Destroy(t); }
        }
    }
}

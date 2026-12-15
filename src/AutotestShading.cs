// Self-test, 3.1: the Post Processing choice, real-time sun shadows, and ambient occlusion (notes\DESIGN.md 3.1,
// "Self-test"). Every picture is a normal autotest picture (pictures folder) with readings at chosen world points.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    public partial class Autotest
    {
        internal struct PicStats
        {
            public double mean, sat, p99, p1, r, g, b;
            public double satLit; public int lit;          // 3.4: saturation over the pixels whose brightest channel is at least 8/255, and how many

            public override string ToString() => $"mean {mean * 255:F1}/255, saturation {sat:F3}, black point (1st percentile) {p1 * 255:F0}/255, white point (99th percentile) {p99 * 255:F0}/255, RGB mean ({r * 255:F0}, {g * 255:F0}, {b * 255:F0})";
        }

        PicStats lastStats;
        // the last picture's pixels (bottom row first, as ReadPixels) and its view-projection, for reading any world point
        Color32[] lastPixels;
        Matrix4x4 lastVP;
        int lastW, lastH;

        static bool ToPixel(Matrix4x4 vp, int w, int h, Vector3 p, out Vector2 s)
        {
            var c = vp * new Vector4(p.x, p.y, p.z, 1f);
            s = default;
            if (c.w <= 1e-4f) return false;
            s = new Vector2((c.x / c.w * 0.5f + 0.5f) * w, (c.y / c.w * 0.5f + 0.5f) * h);
            return s.x >= 3 && s.y >= 3 && s.x < w - 3 && s.y < h - 3;
        }

        /// <summary>the pixels within `radius` meters of `at` (in the picture) that got brighter by 16/255 or more between
        /// two pictures from the same view: their count, their mean brightening, and the peak</summary>
        static (int area, double mean, double peak) MistBlob(Color32[] before, Color32[] after, Matrix4x4 vp, int w, int h, Vector3 at, float radius)
        {
            if (before == null || after == null || before.Length != after.Length || !ToPixel(vp, w, h, at, out var c)) return (0, 0, 0);
            float rpx = ToPixel(vp, w, h, at + Vector3.up * radius, out var top) ? Vector2.Distance(c, top) : 60f;
            int area = 0; double sum = 0, peak = 0;
            for (int y = Mathf.Max(0, (int)(c.y - rpx)); y < Mathf.Min(h, (int)(c.y + rpx) + 1); y++)
                for (int x = Mathf.Max(0, (int)(c.x - rpx)); x < Mathf.Min(w, (int)(c.x + rpx) + 1); x++)
                {
                    if ((x - c.x) * (x - c.x) + (y - c.y) * (y - c.y) > rpx * rpx) continue;
                    Color32 a = before[y * w + x], b2 = after[y * w + x];
                    double d = (0.2126 * (b2.r - a.r) + 0.7152 * (b2.g - a.g) + 0.0722 * (b2.b - a.b));
                    if (d >= 16.0) { area++; sum += d; if (d > peak) peak = d; }
                }
            return (area, area > 0 ? sum / area : 0, peak);
        }

        static double WindowLum(Color32[] px, int w, int h, Vector2 s, int r)
        {
            double sum = 0; int n = 0;
            for (int y = (int)s.y - r; y <= (int)s.y + r; y++)
                for (int x = (int)s.x - r; x <= (int)s.x + r; x++)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    var q = px[y * w + x];
                    sum += 0.2126 * q.r + 0.7152 * q.g + 0.0722 * q.b; n++;
                }
            return n > 0 ? sum / n : -1;
        }

        // ---- the probe: a near-vertical picture pair (sun shadows off, then High) over an area; "sunlit" is read from
        // the rendered High/Off ratio there (the leaves that shade most of the ground have no colliders, so physics
        // cannot tell; round 3's canopy model missed real canopies)
        Color32[] probeOff, probeHigh;
        Matrix4x4 probeVP;
        int probeW, probeH;

        // where to probe for open ground: the open points the frame/trunk checks already proved sunlit, then the lane
        // downrange of the spawn and the clay-thrower pad, then open-ground candidates; at least 4 m apart
        List<Vector3> ProbeCenters(LevelBuilder b, Vector3 sp, Vector3 L, Vector3 side, List<Vector3> known)
        {
            var list = new List<Vector3>();
            void Add(Vector3 p)
            {
                if (!b.GroundBelow(p, out var y)) return;
                p.y = y + 0.01f;
                if (list.Any(x => (x - p).sqrMagnitude < 16f)) return;
                list.Add(p);
            }
            foreach (var k in known) Add(k);
            foreach (float z in new[] { 6f, 12f, 18f, 24f }) Add(sp + new Vector3(0f, 0f, z));
            Add(new Vector3(6.4f, sp.y, 4.4f));
            foreach (var c in OpenGroundCandidates(b, sp, L, side, 6)) Add(c);
            return list;
        }

        /// <summary>the ground point within `radius` of `center` (0.5 m grid) nearest to it for which `ok` holds</summary>
        static bool ProbeSearch(LevelBuilder b, Vector3 center, float radius, Func<Vector3, bool> ok, out Vector3 found)
        {
            found = center;
            float bd = float.MaxValue;
            for (float dz = -radius; dz <= radius; dz += 0.5f)
                for (float dx = -radius; dx <= radius; dx += 0.5f)
                {
                    float d2 = dx * dx + dz * dz;
                    if (d2 > radius * radius || d2 >= bd) continue;
                    var g = center + new Vector3(dx, 0f, dz);
                    if (!b.GroundBelow(g, out var gy) || Mathf.Abs(gy - center.y) > 1.5f) continue;
                    g.y = gy + 0.01f;
                    if (!ok(g)) continue;
                    bd = d2; found = g;
                }
            return bd < float.MaxValue;
        }

        /// <summary>3.4: thin bright bands inside shadows: per pixel the High/Off brightness ratio (where Off reads at least
        /// 8/255), against the median of the 11 pixels of its column around it; a pixel in a shadow (that median under 0.75)
        /// counts as a band when its own ratio is 0.3 above the median. Sunflecks through leaves are taller than the window
        /// and do not count.</summary>
        static (int bands, int shadowed) Bands(Color32[] off, Color32[] high, int W, int H) => Bands(off, high, W, H, null, null);

        static (int bands, int shadowed) Bands(Color32[] off, Color32[] high, int W, int H, bool[] bandMask, bool[] shadowMask)
        {
            if (off == null || high == null || off.Length != high.Length || off.Length != W * H) return (0, 0);
            var r = new float[W * H];
            for (int i = 0; i < r.Length; i++)
            {
                float lo = 0.2126f * off[i].r + 0.7152f * off[i].g + 0.0722f * off[i].b;
                float lh = 0.2126f * high[i].r + 0.7152f * high[i].g + 0.0722f * high[i].b;
                r[i] = lo >= 8f ? lh / lo : -1f;
            }
            int bands = 0, shadowed = 0;
            var win = new float[11];
            for (int y = 5; y < H - 5; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    if (r[i] < 0f) continue;
                    int n = 0;
                    for (int dy = -5; dy <= 5; dy++) { float v = r[i + dy * W]; if (v >= 0f) win[n++] = v; }
                    if (n < 7) continue;
                    Array.Sort(win, 0, n);
                    float med = win[n / 2];
                    if (med >= 0.75f) continue;
                    shadowed++;
                    if (shadowMask != null) shadowMask[i] = true;
                    if (r[i] - med > 0.3f) { bands++; if (bandMask != null) bandMask[i] = true; }
                }
            return (bands, shadowed);
        }

        /// <summary>3.5: pixels that the foliage covers (the picture with the foliage hidden differs by more than 6/255),
        /// grown by 2 pixels</summary>
        static bool[] FoliageMask(Color32[] withF, Color32[] noF, int W, int H)
        {
            var m = new bool[W * H];
            if (withF == null || noF == null || withF.Length != noF.Length) return m;
            var raw = new bool[W * H];
            for (int i = 0; i < raw.Length; i++)
                raw[i] = Math.Abs((0.2126f * withF[i].r + 0.7152f * withF[i].g + 0.0722f * withF[i].b) - (0.2126f * noF[i].r + 0.7152f * noF[i].g + 0.0722f * noF[i].b)) > 6f;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    if (!raw[y * W + x]) continue;
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx >= 0 && yy >= 0 && xx < W && yy < H) m[yy * W + xx] = true;
                        }
                }
            return m;
        }

        struct BandResult { public int shadowed, real, ground, foliage, silhouette, shadowDetail; public byte[] mask; }

        struct FoliageShadowResult { public int shadowed, sunlit, leftNew, leftOld, darkLeft; public double meanNew, meanOld, meanUp, reference; }

        static float Lum(Color32 c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        /// <summary>3.7: the foliage's pixels that the sun's shadow covers (the world-up control at most 0.6 x the shadows-off
        /// picture: that picture darkens every pixel by its shadow map reading alone) and that the game lit with the sun
        /// (3.7.1: in the shadows-off picture at least 0.75 x the median of the foliage the control finds in sunlight). A needle
        /// the game lit from the side away from the sun is dark already, and the shadow rightly leaves it so (3.7.0's run:
        /// the mesh normals' "left at full brightness" pixels had a median of 72/255 against 143 for the darkened ones), so
        /// only the sunlit ones count: how many each resolve leaves at full brightness (at least 0.97 x shadows off), and the
        /// mean ratios on them</summary>
        static FoliageShadowResult FoliageSelfShadow(Color32[] off, Color32[] up, Color32[] now, Color32[] old, bool[] foliage)
        {
            var r = new FoliageShadowResult();
            if (off == null || up == null || now == null || old == null || foliage == null) return r;
            int n = Math.Min(Math.Min(off.Length, up.Length), Math.Min(Math.Min(now.Length, old.Length), foliage.Length));
            var lit = new List<float>();
            for (int i = 0; i < n; i++)
            {
                if (!foliage[i]) continue;
                float lo = Lum(off[i]);
                if (lo >= 20f && Lum(up[i]) / lo >= 0.9f) lit.Add(lo);
            }
            if (lit.Count < 200) return r;
            lit.Sort();
            r.reference = lit[lit.Count / 2];
            float floor = 0.75f * (float)r.reference;
            double sn = 0, so = 0, su = 0;
            for (int i = 0; i < n; i++)
            {
                if (!foliage[i]) continue;
                float lo = Lum(off[i]);
                if (lo < 20f) continue;
                float ru = Lum(up[i]) / lo;
                if (ru >= 0.6f) continue;
                r.shadowed++;
                float rn = Lum(now[i]) / lo, ro = Lum(old[i]) / lo;
                if (lo < floor) { if (rn >= 0.97f) r.darkLeft++; continue; }
                r.sunlit++;
                if (rn >= 0.97f) r.leftNew++;
                if (ro >= 0.97f) r.leftOld++;
                sn += Math.Min(rn, 1.5f); so += Math.Min(ro, 1.5f); su += ru;
            }
            if (r.sunlit > 0) { r.meanNew = sn / r.sunlit; r.meanOld = so / r.sunlit; r.meanUp = su / r.sunlit; }
            return r;
        }

        // 3.7: the crowns in the post_h3vr picture (1600 x 900, rows from the top): left, middle, and right fir groups.
        // H3VR's own screenshot of the level (graded) measured the same way: needle luma p10 37.6, p50 67.7, p90 144.1, so
        // p50/p90 0.47 (0.54 with H3VR's color correction off); 3.6: p50/p90 0.76 (notes\DESIGN.md 3.7)
        static readonly int[][] CrownBoxes = { new[] { 330, 150, 520, 480 }, new[] { 610, 140, 760, 420 }, new[] { 880, 170, 1000, 420 } };

        /// <summary>3.7: luma percentiles (10, 25, 50, 75, 90) of the needle pixels (hue 82-165 degrees, saturation over 0.08,
        /// no bright blue sky) inside the crown boxes; count in n</summary>
        static double[] CrownLuma(Color32[] px, int W, int H, out int n)
        {
            var l = new List<float>();
            n = 0;
            if (px == null || px.Length < W * H) return null;
            foreach (var bx in CrownBoxes)
            {
                int x0 = bx[0] * W / 1600, x1 = bx[2] * W / 1600, y0 = bx[1] * H / 900, y1 = bx[3] * H / 900;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        var c = px[(H - 1 - y) * W + x];
                        float r = c.r, g = c.g, bl = c.b, mx = Math.Max(r, Math.Max(g, bl)), mn = Math.Min(r, Math.Min(g, bl)), d = mx - mn;
                        if (d / Math.Max(mx, 1f) <= 0.08f || d < 1e-3f) continue;
                        float hue = mx == g ? 60f * (bl - r) / d + 120f : mx == r ? (60f * (g - bl) / d + 360f) % 360f : 60f * (r - g) / d + 240f;
                        if (hue < 82f || hue > 165f) continue;
                        if (bl > g && (r + g + bl) / 3f > 120f) continue;
                        l.Add(0.2126f * r + 0.7152f * g + 0.0722f * bl);
                    }
            }
            n = l.Count;
            if (n < 1000) return null;
            l.Sort();
            int cnt = n;
            return new[] { 10, 25, 50, 75, 90 }.Select(q => (double)l[Math.Min(cnt - 1, (int)Math.Round(q / 100.0 * (cnt - 1)))]).ToArray();
        }

        /// <summary>3.5: the band pixels sorted: on foliage (not counted), at an object's outline (the hit distance of the pixel
        /// rays 3 rows up and down is not smooth, or a ray misses: not counted), and the rest (counted; "ground" when the ray
        /// hits the level's ground). mask: 1 counted, 2 foliage, 3 outline</summary>
        static BandResult ClassifyBands(LevelBuilder b, Color32[] off, Color32[] high, bool[] foliage, bool[] control, Matrix4x4 vp, int W, int H)
        {
            var res = new BandResult { mask = new byte[W * H] };
            var band = new bool[W * H]; var sh = new bool[W * H];
            Bands(off, high, W, H, band, sh);
            for (int i = 0; i < sh.Length; i++) if (sh[i] && !foliage[i]) res.shadowed++;
            var inv = vp.inverse;
            var hits = new RaycastHit[16];
            float Dist(int x, int y, out RaycastHit hit)
            {
                hit = default;
                float nx = (x + 0.5f) / W * 2f - 1f, ny = (y + 0.5f) / H * 2f - 1f;
                var a = inv.MultiplyPoint(new Vector3(nx, ny, -1f)); var c = inv.MultiplyPoint(new Vector3(nx, ny, 1f));
                var dir = (c - a).normalized;
                int n = Physics.RaycastNonAlloc(a, dir, hits, 200f, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue;
                for (int k = 0; k < n; k++)
                {
                    var h = hits[k];
                    if (h.collider == null || h.collider.GetComponentInParent<Footlong.Player>() != null) continue;
                    if (h.distance < best) { best = h.distance; hit = h; }
                }
                return best;
            }
            for (int y = 3; y < H - 3; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    if (!band[i]) continue;
                    if (foliage[i]) { res.foliage++; res.mask[i] = 2; continue; }
                    // 3.6: outlines across both screen axes (3.5 tested rows only, and missed the trunks' and blades' sides)
                    float d0 = Dist(x, y, out var h0), du = Dist(x, y + 3, out _), dd = Dist(x, y - 3, out _);
                    float dl = x >= 3 ? Dist(x - 3, y, out _) : d0, dr = x < W - 3 ? Dist(x + 3, y, out _) : d0;
                    if (d0 == float.MaxValue || du == float.MaxValue || dd == float.MaxValue || dl == float.MaxValue || dr == float.MaxValue ||
                        Math.Abs(du + dd - 2f * d0) > 0.1f * d0 || Math.Abs(dl + dr - 2f * d0) > 0.1f * d0) { res.silhouette++; res.mask[i] = 3; continue; }
                    bool ground = b.IsLevelCollider(h0.collider) && h0.normal.y > 0.6f;
                    if (ground && control != null && Near(control, x, y, W, H)) { res.shadowDetail++; res.mask[i] = 4; continue; }
                    res.real++; res.mask[i] = 1;
                    if (ground) res.ground++;
                }
            return res;
        }

        // the control's band mask at this pixel or one pixel around it
        static bool Near(bool[] m, int x, int y, int W, int H)
        {
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx >= 0 && yy >= 0 && xx < W && yy < H && m[yy * W + xx]) return true;
                }
            return false;
        }

        static void SaveBandMask(Color32[] px, byte[] mask, int W, int H, string path)
        {
            if (px == null || mask == null) return;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            try
            {
                var o = new Color32[px.Length];
                for (int i = 0; i < px.Length; i++)
                    o[i] = mask[i] == 1 ? new Color32(255, 0, 255, 255) : mask[i] == 2 ? new Color32(0, 255, 255, 255) : mask[i] == 3 ? new Color32(255, 255, 0, 255) : mask[i] == 4 ? new Color32(0, 255, 0, 255) : px[i];
                tex.SetPixels32(o); tex.Apply(false);
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch (Exception) { }
            finally { Destroy(tex); }
        }

        static bool GroundAt(LevelBuilder b, Vector3 p, out Vector3 g)
        {
            g = p;
            if (!b.GroundBelow(p, out var y)) return false;
            g.y = y + 0.01f;
            return true;
        }

        static bool SunRayClear(Vector3 p, Vector3 L) => !Physics.Raycast(p + L * 0.05f, L, 300f, ~0, QueryTriggerInteraction.Ignore);

        IEnumerator Probe(LevelBuilder b, string name, Vector3 center, string post, float height = 9f)
        {
            var from = center + new Vector3(0f, height, -height * 0.28f);
            yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, false, post));
            yield return StartCoroutine(Picture(b, name + "_off", from, center, 70f));
            probeOff = lastPixels;
            yield return StartCoroutine(SetGraphics("High", false, post));
            yield return StartCoroutine(Picture(b, name + "_high", from, center, 70f));
            probeHigh = lastPixels; probeVP = lastVP; probeW = lastW; probeH = lastH;
        }

        /// <summary>High/Off brightness at a world point in the last probe (7 x 7 pixels); -1 when not in view</summary>
        double ProbeRatio(Vector3 p)
        {
            if (probeOff == null || probeHigh == null || !ToPixel(probeVP, probeW, probeH, p, out var s)) return -1;
            double off = WindowLum(probeOff, probeW, probeH, s, 3), high = WindowLum(probeHigh, probeW, probeH, s, 3);
            return off > 2 ? high / off : -1;
        }

        bool ProbeSunlit(Vector3 p) { double r = ProbeRatio(p); return r >= 0.95 && r <= 1.05; }

        internal static PicStats ImgStats(Color32[] px)
        {
            var s = new PicStats();
            if (px == null || px.Length == 0) return s;
            var hist = new int[256];
            double sum = 0, sat = 0, r = 0, g = 0, b = 0, satLit = 0; int lit = 0;
            foreach (var q in px)
            {
                double l = (0.2126 * q.r + 0.7152 * q.g + 0.0722 * q.b) / 255.0;
                sum += l; r += q.r; g += q.g; b += q.b;
                int mx = Math.Max(q.r, Math.Max(q.g, q.b)), mn = Math.Min(q.r, Math.Min(q.g, q.b));
                sat += mx > 0 ? (mx - mn) / (double)mx : 0;
                if (mx >= 8) { satLit += (mx - mn) / (double)mx; lit++; }
                hist[Mathf.Clamp((int)(l * 255 + 0.5), 0, 255)]++;
            }
            int n = px.Length, acc = 0, p99 = 255, p1 = -1;
            for (int i = 0; i < 256; i++) { acc += hist[i]; if (p1 < 0 && acc >= n * 0.01) p1 = i; if (acc >= n * 0.99) { p99 = i; break; } }
            s.satLit = lit > 0 ? satLit / lit : 0; s.lit = lit;
            s.mean = sum / n; s.sat = sat / n; s.p99 = p99 / 255.0; s.p1 = Math.Max(0, p1) / 255.0; s.r = r / n / 255; s.g = g / n / 255; s.b = b / n / 255;
            return s;
        }

        // log lines this stage causes: shader, RenderGraph, render-pass, or null-reference errors and warnings
        readonly List<string> shadingLog = new List<string>();

        void OnShadingLog(string msg, string stack, LogType type)
        {
            if (type == LogType.Log || msg == null) return;
            if (msg.IndexOf("Shader", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf("RenderGraph", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("Render Graph", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf("Render Pass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("RenderPass", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf("NullReference", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("F45", StringComparison.Ordinal) >= 0 || type == LogType.Exception)
                if (shadingLog.Count < 50) shadingLog.Add($"[{type}] {msg.Split('\n')[0]}");
        }

        IEnumerator SetGraphics(string shadow, bool ao, string post, int frames = 4)
        {
            if (F45Graphics.CfgShadow.Value != shadow) F45Graphics.CfgShadow.Value = shadow;
            if (F45Graphics.CfgAo.Value != ao) F45Graphics.CfgAo.Value = ao;
            if (F45Graphics.CfgPost.Value != post) F45Graphics.CfgPost.Value = post;
            for (int i = 0; i < frames; i++) yield return null;
        }

        IEnumerator ShadingChecks(LevelBuilder b)
        {
            bool night = b.Variant == "night";
            string s0 = F45Graphics.CfgShadow.Value, p0 = F45Graphics.CfgPost.Value; bool a0 = F45Graphics.CfgAo.Value;
            shadingLog.Clear();
            Application.logMessageReceived += OnShadingLog;
            GameObject cube = null;
            try
            {
                var sp = b.SpawnPos;
                // 3.1 (grading round): the day's trilight ambient must be what Unity shades H3VR's gradient with (a flat
                // color c shades as c); before, the projection was about 1.9 x too strong (shadows 2.3 x too bright and bluer
                // than in the user's H3VR screenshot)
                if (Plugin.Scene != null && Plugin.Scene.environment != null && Plugin.Scene.environment.TryGetValue(b.Variant, out var envd) && (envd.ambient.mode == 1 || envd.ambient.mode == 3))
                {
                    Color sky = Env.Col(envd.ambient.sky).linear, eq = envd.ambient.mode == 3 ? sky : Env.Col(envd.ambient.equator).linear, gr = envd.ambient.mode == 3 ? sky : Env.Col(envd.ambient.ground).linear;
                    float worst = 0f; var sbA = new System.Text.StringBuilder();
                    foreach (var (dn, dir) in new[] { ("up", Vector3.up), ("down", Vector3.down), ("side", Vector3.right), ("slope", new Vector3(0f, 0.8f, 0.6f).normalized) })
                    {
                        Color want = Env.TrilightExpected(sky, eq, gr, dir) * Plugin.CfgAmbient.Value, got = Env.Eval(RenderSettings.ambientProbe, dir);
                        for (int c = 0; c < 3; c++) worst = Mathf.Max(worst, Mathf.Abs(got[c] - want[c]) / Mathf.Max(want[c], 1e-3f));
                        sbA.Append($"{dn} {got} (H3VR {want}); ");
                    }
                    Check("the ambient is H3VR's gradient as Unity shades it (a flat color c shades as c)", worst < 0.04,
                          sbA + $"worst {worst * 100:F1} % (pass under 4 %); projection scale {LevelBuilder.Last?.AmbientScale}");
                }
                Log("shading: bundle " + F45Shading.BundleState);
                Log("shading: " + F45Shading.Status + "; post-processing: " + F45PostFx.Status);

                // ---- 3.7: H3VR's terrain drawn without specular highlights and sky reflections (H3VR's own keywords)
                {
                    int grassBase = 0, grassOff = 0;
                    var seen = new HashSet<Material>();
                    foreach (var r in b.GetComponentsInChildren<Renderer>(true))
                        foreach (var m in r.sharedMaterials)
                        {
                            if (m == null || !seen.Add(m) || !m.name.Contains("_layer0")) continue;
                            grassBase++;
                            if (m.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF") && m.IsKeywordEnabled("_ENVIRONMENTREFLECTIONS_OFF")) grassOff++;
                        }
                    Check("H3VR's terrain without specular highlights or sky reflections, as H3VR drew it", grassBase > 0 && grassOff == grassBase && Materials.SpecOff > 0,
                          $"ground base layers {grassOff} of {grassBase} with Footlong Standard's _SPECULARHIGHLIGHTS_OFF and _ENVIRONMENTREFLECTIONS_OFF; materials so made {Materials.SpecOff}, " +
                          $"left with them (alpha-tested: no such variant in the game) {Materials.SpecOffSkipped} (H3VR: _SPECULARHIGHLIGHTS_OFF and _GLOSSYREFLECTIONS_OFF on its terrain)");
                }

                // ---- post-processing: H3VR2 vs H3VR, compared with H3VR's own thumbnail of this level
                var from = sp + new Vector3(0f, 1.7f, 0f);
                var to = sp + new Vector3(0f, 1.2f, 25f);
                yield return StartCoroutine(SetGraphics(s0, false, "H3VR2"));
                bool noVolume = F45PostFx.Active == null;
                yield return StartCoroutine(Picture(b, "post_h3vr2", from, to, 70f));
                var stH2 = lastStats;
                yield return StartCoroutine(SetGraphics(s0, false, "H3VR"));
                var vol = F45PostFx.Active;
                var stack = VolumeManager.instance.stack;
                var tmMode = stack?.GetComponent<Tonemapping>()?.mode.value.ToString() ?? "?";
                var ca = stack?.GetComponent<ColorAdjustments>();
                var wbc = stack?.GetComponent<WhiteBalance>();
                var bloom = stack?.GetComponent<Bloom>();
                yield return StartCoroutine(Picture(b, "post_h3vr", from, to, 70f));
                var stH1 = lastStats;
                var crown = CrownLuma(lastPixels, lastW, lastH, out int crownN);
                // 3.7.1: the same view with 3.6's normals on the foliage, to show what the mesh normals change at this distance
                double[] crownOld = null; int crownOldN = 0;
                if (!night && F45Shading.ShadowsOn)
                {
                    var keepStats = lastStats; var keepPx = lastPixels;
                    F45Pass.FoliageNormalsOff = true;
                    try { yield return StartCoroutine(Picture(b, "post_h3vr_foliagedepthnormals", from, to, 70f)); }
                    finally { F45Pass.FoliageNormalsOff = false; }
                    crownOld = CrownLuma(lastPixels, lastW, lastH, out crownOldN);
                    lastStats = keepStats; lastPixels = keepPx;
                }
                string thumbFile = Path.Combine(Plugin.CacheDir ?? ".", night ? "thumb_night.png" : "thumb_day.png");
                string thumb = "no thumbnail";
                PicStats stT = default;
                if (File.Exists(thumbFile))
                {
                    var t = new Texture2D(2, 2);
                    try { if (t.LoadImage(File.ReadAllBytes(thumbFile))) { stT = ImgStats(t.GetPixels32()); thumb = stT.ToString(); } }
                    finally { Destroy(t); }
                }
                Check("Post Processing H3VR: H3VR's grading volume in the level, H3VR2: none",
                      noVolume && vol != null && vol.isGlobal && Mathf.Approximately(vol.priority, F45PostFx.Priority) && Math.Abs(stH1.mean - stH2.mean) + Math.Abs(stH1.sat - stH2.sat) > 0.005,
                      $"H3VR2: volume {(noVolume ? "none" : "present")}, {stH2}; H3VR: volume {(vol != null ? $"{vol.name} layer {vol.gameObject.layer} priority {vol.priority}" : "none")}, {stH1}; " +
                      $"camera stack: tonemapping {tmMode}, exposure {ca?.postExposure.value}, contrast {ca?.contrast.value}, saturation {ca?.saturation.value}, temperature {wbc?.temperature.value}, " +
                      $"bloom intensity {bloom?.intensity.value:F3} threshold {bloom?.threshold.value} scatter {bloom?.scatter.value:F2} levels {bloom?.maxIterations.value}");
                // round 1: URP's LDR grading after ACES lifted black to about 24/255 and drained the night's color. H3VR's own
                // order keeps the blacks where H3VR2's tone curve has them and the night's saturation near H3VR2's
                // like for like (same view, same shadows): the H3VR2 picture's black point carried through both tone curves
                // (offline table of H3VR's curve against H3VR2's GT, for gray; DESIGN.md 3.1 round 3). H3VR's curve shows
                // dark values brighter than GT does, so a higher black point is expected; round 1's LDR lift was +20 more
                double predP1 = ToneMap(stH2.p1 * 255, night) / 255;
                // 3.4: saturation over the pixels with some light in them (brightest channel at least 8/255): 3.3's night
                // pictures are 99.8 % black, where 1/255 pixels with one channel lit count as fully saturated, so the
                // whole-picture mean was noise (0.045 vs 0.107); over the lit pixels H3VR's grading is the more saturated
                bool satComparable = stH1.lit >= 500 && stH2.lit >= 500;
                Check("Post Processing H3VR keeps H3VR's black level and color (grading in H3VR's order)",
                      Math.Abs(stH1.p1 - predP1) <= 6.0 / 255 && (!satComparable || stH1.satLit >= 0.7 * stH2.satLit) && (satComparable || night),
                      $"{(F45PostFx.Exact ? "exact (grading pass, " + F45PostFx.GradeDraws + " draws so far)" : "fitted URP values (no grading pass)")}, exposure {F45PostFx.Exposure:+0.00;-0.00} EV; " +
                      $"black point H3VR {stH1.p1 * 255:F0}/255, H3VR2 {stH2.p1 * 255:F0}/255, H3VR's curve predicts {predP1 * 255:F0}/255 from it (pass: within 6); " +
                      $"saturation over the lit pixels {stH1.satLit:F3} ({stH1.lit} px) vs {stH2.satLit:F3} ({stH2.lit} px) (pass: at least 0.7 x{(satComparable ? "" : "; under 500 lit pixels: not compared")}); whole picture {stH1.sat:F3} vs {stH2.sat:F3}");
                Log($"post-processing vs H3VR's own thumbnail ({Path.GetFileName(thumbFile)}: {thumb}): H3VR2 picture mean {(stH2.mean - stT.mean) * 255:+0.0;-0.0}/255, saturation {stH2.sat - stT.sat:+0.000;-0.000}, white point {(stH2.p99 - stT.p99) * 255:+0;-0}; " +
                    $"H3VR picture mean {(stH1.mean - stT.mean) * 255:+0.0;-0.0}/255, saturation {stH1.sat - stT.sat:+0.000;-0.000}, white point {(stH1.p99 - stT.p99) * 255:+0;-0} (a sanity measure only: different views)");
                Log("post-processing volumes: " + F45PostFx.DescribeVolumes());
                // 3.7: the crowns' light and dark structure against H3VR's screenshot (by day, with the sun's shadows on)
                if (!night && F45Shading.ShadowsOn)
                {
                    double ratio = crown != null && crown[4] > 0 ? crown[2] / crown[4] : -1;
                    Check("the trees' crowns as dark inside as in H3VR (lit and shadowed needles)", ratio >= 0.40 && ratio <= 0.58,
                          crown == null ? $"too few needle pixels in the crown boxes ({crownN})" :
                          $"post_h3vr crowns, {crownN} needle pixels: luma p10 {crown[0]:F1}, p25 {crown[1]:F1}, p50 {crown[2]:F1}, p75 {crown[3]:F1}, p90 {crown[4]:F1}; p50/p90 {ratio:F2} " +
                          (crownOld != null ? $"; with 3.6's normals on the foliage (post_h3vr_foliagedepthnormals.png) p50 {crownOld[2]:F1}, p90 {crownOld[4]:F1}, p50/p90 {crownOld[2] / Math.Max(crownOld[4], 1):F2}" : "") +
                          " (H3VR's screenshot 0.47, with its color correction off 0.54, measured on a near fir; these boxes hold farther firs against the sky; 3.6: 0.76; 3.7.0: 0.64; pass 0.40-0.58)");
                }

                // ---- the shader bundle
                Check("shader bundle loaded and its shaders supported", F45Shading.ShadowsAvailable && F45Shading.AoAvailable, F45Shading.BundleState);
                if (!F45Shading.ShadowsAvailable && !F45Shading.AoAvailable) { Log("shadow and AO checks skipped: no usable shader bundle"); yield break; }

                var sun = RenderSettings.sun;
                bool shadowsHere = sun != null && (!night || F45Graphics.NightShadows);
                Vector3 L = sun != null ? -sun.transform.forward : Vector3.up;
                Log($"sun {(sun != null ? sun.name : "none")}: toward the sun {L}, color x intensity {F45Shading.SunColor()}; ambient up {F45Shading.EvalPoly(Vector3.up)} (Unity {Env.Eval(RenderSettings.ambientProbe, Vector3.up)}), down {F45Shading.EvalPoly(Vector3.down)} (Unity {Env.Eval(RenderSettings.ambientProbe, Vector3.down)})");

                // ---- frame time per setting
                var times = new List<string>();
                foreach (var (sh, ao) in new[] { (F45Graphics.ShadowOffName, false), ("Medium", false), ("High", false), ("Ultra", false), ("High", true), (F45Graphics.ShadowOffName, true) })
                {
                    if (!F45Shading.AoAvailable && ao) continue;
                    yield return StartCoroutine(SetGraphics(sh, ao, p0, 30));
                    float sum = 0, mx = 0; int fr = 0; float until = Time.realtimeSinceStartup + 2f;
                    while (Time.realtimeSinceStartup < until) { yield return null; float dt = Time.unscaledDeltaTime; sum += dt; fr++; if (dt > mx) mx = dt; }
                    times.Add($"{(sh == F45Graphics.ShadowOffName ? "Off" : sh)}{(ao ? " + AO" : "")} {sum / Math.Max(1, fr) * 1000f:F2} ms (worst {mx * 1000f:F1})");
                }
                Check("frame time per setting", times.Count > 0, string.Join(", ", times) + $" (desktop window, no headset; {F45Pass.TargetInfo})");

                var knownSunlit = new List<Vector3>();   // open points the shadow checks proved sunlit (reused below)
                if (shadowsHere && F45Shading.ShadowsAvailable)
                {
                    // ---- a point in the shadow of a level object (geometry: its sun ray hits the object) and sunlit ground
                    // next to it (the probe: High/Off about 1 there in a near-vertical picture pair)
                    var pairs = new List<(string, Vector3, Vector3, string)>();
                    foreach (bool frames in new[] { true, false })
                    {
                        string tag = frames ? "frames" : "trees";
                        var cands = ShadowCandidates(b, sp, L, frames, 4);
                        bool got = false;
                        for (int ci = 0; ci < cands.Count && !got; ci++)
                        {
                            var (g, what) = cands[ci];
                            yield return StartCoroutine(Probe(b, $"shadow_{tag}_probe{ci + 1}", g, p0));
                            double rp = ProbeRatio(g);
                            if (rp < 0 || rp > 0.85) { Log($"shadow candidate {tag} {ci + 1} at {g} ({what}): High/Off {rp:F2} in the probe, not in shadow there; next"); continue; }
                            if (!ProbeOpenNear(b, g, L, out var q)) { Log($"shadow candidate {tag} {ci + 1} at {g} ({what}): no sunlit ground within 5 m in the probe; next"); continue; }
                            pairs.Add((tag, g, q, $"{what}; probe High/Off {rp:F2} at the shadow point, {ProbeRatio(q):F2} at the open point"));
                            knownSunlit.Add(q);
                            got = true;
                        }
                        if (!got) Log($"no {tag} shadow pair: {cands.Count} candidate(s) tried");
                    }
                    if (pairs.Count == 0) Check("a shadowed and a sunlit ground point found", false, "no level object between the ground and the sun within 40 m of the spawn had sunlit ground next to its shadow");
                    foreach (var (tag, p, q, what) in pairs)
                    {
                        var mid = (p + q) * 0.5f;
                        var away = new Vector3(-L.x, 0f, -L.z).normalized;
                        float sep = Vector3.Distance(p, q);
                        var camPos = mid + away * (3.5f + sep) + Vector3.up * (2.6f + 0.5f * sep);
                        var ratios = new Dictionary<string, (double s, double o)>();
                        foreach (var level in new[] { F45Graphics.ShadowOffName, "High", "Ultra" })
                        {
                            yield return StartCoroutine(SetGraphics(level, false, p0));
                            readings = new List<(string, List<Vector3>)> { ("shadow", new List<Vector3> { p }), ("open", new List<Vector3> { q }) };
                            yield return StartCoroutine(Picture(b, $"shadow_{tag}_{(level == F45Graphics.ShadowOffName ? "low" : level.ToLowerInvariant())}", camPos, mid, 55f));
                            readings = null;
                            lastReadings.TryGetValue("shadow", out var rs); lastReadings.TryGetValue("open", out var ro);
                            ratios[level] = (rs, ro);
                        }
                        double rOff = ratios[F45Graphics.ShadowOffName].o > 0 ? ratios[F45Graphics.ShadowOffName].s / ratios[F45Graphics.ShadowOffName].o : -1;
                        double rHigh = ratios["High"].o > 0 ? ratios["High"].s / ratios["High"].o : -1;
                        double rUltra = ratios["Ultra"].o > 0 ? ratios["Ultra"].s / ratios["Ultra"].o : -1;
                        double openHigh = ratios[F45Graphics.ShadowOffName].o > 0 ? ratios["High"].o / ratios[F45Graphics.ShadowOffName].o : -1;
                        string detail = $"{what}: shadow point {p}, open point {q}; shadow/open Off {rOff:F3}, High {rHigh:F3}, Ultra {rUltra:F3} (pass: High and Ultra under 0.8 x Off); open ground High/Off {openHigh:F3} (pass 0.93-1.07: no acne in the sun)";
                        Check($"sun shadow of {(tag == "frames" ? "a target frame or prop" : "a tree trunk")} on the ground", rOff > 0 && rHigh > 0 && rHigh < 0.8 * rOff && rUltra > 0 && rUltra < 0.8 * rOff && openHigh > 0.93 && openHigh < 1.07, detail);
                        // as dark as H3VR's: in the user's H3VR screenshot a shadow on sunlit ground reads 0.29 of the sunlit
                        // ground next to it (display luma, H3VR's grading); round 4 measured 0.44 here before the ambient fix
                        if (p0 == "H3VR" && rOff > 0 && rHigh > 0)
                            Check($"sun shadow as dark as in H3VR ({tag})", rHigh / rOff < 0.40,
                                  $"shadow/sunlit ground, normalized by the shadows-off picture: {rHigh / rOff:F3} (H3VR's screenshot: 0.29 at a canopy shadow on its hill grass; pass under 0.40)");
                        if (tag == pairs[0].Item1)
                        {
                            // stereo sanity: two eyes 64 mm apart must both see the shadow at the same world point
                            yield return StartCoroutine(SetGraphics("High", false, p0));
                            var right = Vector3.Cross(Vector3.up, (mid - camPos).normalized).normalized;
                            var eyes = new List<double>();
                            foreach (var sgn in new[] { -1f, 1f })
                            {
                                readings = new List<(string, List<Vector3>)> { ("shadow", new List<Vector3> { p }), ("open", new List<Vector3> { q }) };
                                yield return StartCoroutine(Picture(b, $"shadow_{tag}_eye{(sgn < 0 ? "L" : "R")}", camPos + right * (0.032f * sgn), mid + right * (0.032f * sgn), 55f));
                                readings = null;
                                lastReadings.TryGetValue("shadow", out var es); lastReadings.TryGetValue("open", out var eo);
                                eyes.Add(eo > 0 ? es / eo : -1);
                            }
                            // what this is about: both eyes put the shadow on the same world point (their readings agree)
                            bool agree = eyes.All(e => e > 0) && Math.Abs(eyes[0] - eyes[1]) <= 0.06 * Math.Max(eyes[0], eyes[1]);
                            Check("the shadow stays on its world point for two eye positions", agree,
                                  $"shadow/open left {eyes[0]:F3}, right {eyes[1]:F3} (pass: within 6 % of each other; Off {rOff:F3}, High from the middle {rHigh:F3}); each picture reconstructs positions from its own view matrices");
                        }
                    }

                    // ---- 3.4: close to the ground at a grazing angle, no bright bands inside shadows (3.3's close grip
                    // picture showed them along the grass patches' far edges). Three pictures per view: shadows off, High,
                    // and High with 3.1's pixel normals (proof the view would show the fault); bands are pixels much
                    // brighter in High/Off than the column median 5 pixels up and down inside a shadow
                    {
                        var views = new List<(string name, Vector3 from, Vector3 to)>();
                        // the view of 3.3's picture grip_ClayPotLarge_palm_Right_b, beside the spawn (the bin's and a
                        // tree's shadows on the grass patches)
                        views.Add(("close_grazing_spawn", new Vector3(-0.35f, 0.36f, -0.75f), new Vector3(-0.03f, 0.16f, -0.97f)));
                        if (pairs.Count > 0)
                        {
                            var sp0 = pairs.FirstOrDefault(x => x.Item1 == "trees"); if (sp0.Item1 == null) sp0 = pairs[0];
                            var gpnt = sp0.Item2;
                            for (int k = 0; k < 8; k++)
                            {
                                var dir = Quaternion.AngleAxis(45f * k, Vector3.up) * Vector3.forward;
                                if (!GroundAt(b, gpnt + dir * 2.2f, out var c)) continue;
                                c.y += 0.34f;
                                if (Physics.Linecast(c, gpnt + Vector3.up * 0.05f, ~0, QueryTriggerInteraction.Ignore)) continue;
                                views.Add(("close_grazing_shadow", c, gpnt));
                                break;
                            }
                        }
                        var sbB = new System.Text.StringBuilder(); bool bandsOk = true; int viewsRead = 0;
                        var foliageViews = new List<(string, FoliageShadowResult)>();
                        foreach (var (vname, vf, vt) in views)
                        {
                            yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, false, p0));
                            yield return StartCoroutine(Picture(b, vname + "_off", vf, vt, 60f));
                            var pOff = lastPixels;
                            yield return StartCoroutine(SetGraphics("High", false, p0));
                            // 4.1: these checks are about the Surface normals (3.4 to 3.8), the option Graphics.ShadowNormals
                            // keeps; the shipped default is Pixel since 3.8.10 (the user's choice: 3.1's look), so they set
                            // Surface for their two pictures and put the player's value back
                            string normals0 = Plugin.CfgShadowNormals.Value;
                            Plugin.CfgShadowNormals.Value = "Surface";
                            Color32[] pNew, pFolOld;
                            try
                            {
                                yield return StartCoroutine(Picture(b, vname + "_high", vf, vt, 60f));
                                pNew = lastPixels;
                                // 3.7: the same with the foliage's mesh normals left out (3.6's resolve on the needles)
                                F45Pass.FoliageNormalsOff = true;
                                try { yield return StartCoroutine(Picture(b, vname + "_foliagedepthnormals", vf, vt, 60f)); }
                                finally { F45Pass.FoliageNormalsOff = false; }
                                pFolOld = lastPixels;
                            }
                            finally { Plugin.CfgShadowNormals.Value = normals0; }
                            F45Pass.NormalMode = 1;
                            try { yield return StartCoroutine(Picture(b, vname + "_pixelnormals", vf, vt, 60f)); }
                            finally { F45Pass.NormalMode = 0; }
                            var pOld = lastPixels; var vp = lastVP; int W = lastW, H = lastH;
                            // 3.5: where the new normal falls back to 3.1's (magenta in this picture)
                            F45Pass.NormalMode = 2;
                            try { yield return StartCoroutine(Picture(b, vname + "_fallback", vf, vt, 60f)); }
                            finally { F45Pass.NormalMode = 0; }
                            var pFb = lastPixels;
                            // 3.6: the control: the resolve with world up as every pixel's normal (the flat ground's true
                            // normal). A band on the ground that this picture shows as well does not come from the normal: it is
                            // the shadow itself (sunflecks through the leaves, shadow-map steps), foreshortened at a grazing
                            // angle into a dash one pixel tall
                            F45Pass.NormalMode = 3;
                            try { yield return StartCoroutine(Picture(b, vname + "_upnormal", vf, vt, 60f)); }
                            finally { F45Pass.NormalMode = 0; }
                            var pUp = lastPixels;
                            // 3.5: a fourth picture with the foliage hidden (shadows off): the pixels it changes are leaves, whose
                            // sunflecks and self-shadowing are real light, not bands (3.4's mask showed most of the shadow view's
                            // marks in the trees' foliage)
                            var hidden = new List<Renderer>();
                            foreach (var r in b.GetComponentsInChildren<Renderer>(false))
                            {
                                var m = r != null ? r.sharedMaterial : null;
                                if (m == null || r.forceRenderingOff || !m.IsKeywordEnabled("_ALPHATEST_ON") || m.name.Contains("_layer") || m.name.Contains("_mix")) continue;
                                r.forceRenderingOff = true; hidden.Add(r);
                            }
                            yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, false, p0));
                            try { yield return StartCoroutine(Picture(b, vname + "_nofoliage", vf, vt, 60f)); }
                            finally { foreach (var r in hidden) if (r != null) r.forceRenderingOff = false; }
                            var pNoFol = lastPixels;
                            var foliage = FoliageMask(pOff, pNoFol, W, H);
                            var upBand = new bool[W * H]; Bands(pOff, pUp, W, H, upBand, null);
                            var fsr = FoliageSelfShadow(pOff, pUp, pNew, pFolOld, foliage);
                            if (fsr.sunlit >= 2000) foliageViews.Add((vname, fsr));
                            var rN = ClassifyBands(b, pOff, pNew, foliage, upBand, vp, W, H);
                            var rO = ClassifyBands(b, pOff, pOld, foliage, upBand, vp, W, H);
                            SaveBandMask(pNew, rN.mask, W, H, Path.Combine(_out, $"F45_{b.Variant}_{vname}_bands.png"));
                            SaveBandMask(pOld, rO.mask, W, H, Path.Combine(_out, $"F45_{b.Variant}_{vname}_bands_pixelnormals.png"));
                            double fN = rN.shadowed > 0 ? (double)rN.real / rN.shadowed : 0, fO = rO.shadowed > 0 ? (double)rO.real / rO.shadowed : 0;
                            int fbAll = 0, fbBands = 0;
                            for (int i = 0; i < pFb.Length && i < rN.mask.Length; i++)
                            {
                                bool fb = pFb[i].g <= 2 && pFb[i].r >= 8 && pFb[i].b >= 8;
                                if (fb) { fbAll++; if (rN.mask[i] == 1) fbBands++; }
                            }
                            bool conclusive = fO >= 0.005;
                            bool ok = rN.shadowed >= 2000 && fN <= 0.004 && (!conclusive || fN <= 0.25 * fO);
                            if (rN.shadowed >= 2000) { viewsRead++; bandsOk &= ok; }
                            sbB.Append($"{vname} (from {vf}): shadowed pixels off the foliage {rN.shadowed}; bands on surfaces {fN * 100:F2} % ({rN.real} px, of them on the ground {rN.ground}) with the 3.5 normals, " +
                                       $"{fO * 100:F2} % ({rO.real} px) with 3.1's pixel normals{(conclusive ? "" : " (they show none here either: inconclusive)")}; not counted: {rN.foliage} px on foliage, {rN.silhouette} px at object outlines, {rN.shadowDetail} px on the ground that the world-up control shows too (the shadow's own detail) " +
                                       $"(3.1: {rO.foliage}, {rO.silhouette}, {rO.shadowDetail}); fallback to the pixel normal on {fbAll} px ({fbBands} of the counted bands); mask {vname}_bands.png (magenta counted, cyan foliage, yellow outlines, green shadow detail), fallback {vname}_fallback.png (magenta); ");
                        }
                        Check("no bright bands inside shadows close to the ground at a grazing angle (Graphics.ShadowNormals = Surface)", viewsRead > 0 && bandsOk,
                              sbB + "(pass: at most 0.4 % of the shadowed pixels off the foliage, and at most a quarter of 3.1's where those show bands)");
                        // 3.7: the needles in the sun's shadow (the shadow map's, read through the world-up control) are darkened:
                        // 3.6's depth-rebuilt normal left half of them at full brightness (it faced away from the sun)
                        {
                            var sbF = new System.Text.StringBuilder(); bool folOk = foliageViews.Count > 0;
                            foreach (var (fv, fr) in foliageViews)
                            {
                                double fNew = (double)fr.leftNew / fr.sunlit, fOld = (double)fr.leftOld / fr.sunlit;
                                folOk &= fNew <= 0.20 && (fOld < 0.10 || fNew <= 0.75 * fOld);
                                sbF.Append($"{fv}: {fr.shadowed} needle and leaf pixels in the sun's shadow (world-up control under 0.6 x shadows off), {fr.sunlit} of them lit by the sun in the game's own picture " +
                                           $"(shadows off at least 0.75 x {fr.reference:F0}/255, the median of the foliage in sunlight); of those left at full brightness (High/Off at least 0.97) {fNew * 100:F1} % with the mesh normals, " +
                                           $"{fOld * 100:F1} % with 3.6's depth normals ({fv}_foliagedepthnormals.png); mean High/Off {fr.meanNew:F3} vs {fr.meanOld:F3} (world-up control {fr.meanUp:F3}); " +
                                           $"not counted: {fr.darkLeft} px the game lit away from the sun, left as they are; ");
                            }
                            Check("the trees' needles and leaves darken in the sun's shadow (their own and each other's; Graphics.ShadowNormals = Surface)", folOk,
                                  sbF + "(pass: at most 20 % of the sunlit ones left at full brightness, and at most 0.75 x 3.6's where 3.6 left 10 % or more; " +
                                  (foliageViews.Count == 0 ? "no view had 2000 such pixels: " : "") + "3.7.0's run: close_grazing_spawn 17.9 % vs 25.9 %, close_grazing_shadow 7.9 % vs 48.0 %)");
                        }
                        Check("the foliage normals pass drew (3.7)", F45Pass.FoliageNormalExecuted > 0 && F45Pass.FoliageNormalUnbound == 0 && b.FoliageRenderers > 0,
                              $"foliage renderers tagged {b.FoliageRenderers}; normals pass recorded {F45Pass.FoliageNormalDraws}, executed {F45Pass.FoliageNormalExecuted}; resolves that found its target missing (and fell back to 3.6's normals) {F45Pass.FoliageNormalUnbound}" +
                              (F45Pass.FoliageNormalExecuted == 0 ? ": the foliage normals pass did not draw" : ""));
                    }

                    // ---- a moving object's shadow moves
                    var mat = b.OpaqueMaterial();
                    var side = Vector3.Cross(Vector3.up, new Vector3(L.x, 0f, L.z).normalized).normalized;
                    if (side.sqrMagnitude < 0.5f) side = Vector3.right;
                    bool spotsOk = false; Vector3 g1 = sp, g2 = sp;
                    // round 4 probed six fixed spots and found none; now each probe's whole area (5 m around its center)
                    // is searched for two sunlit spots 3 m apart, starting where the shadow checks already found sunlight
                    var openCands = ProbeCenters(b, sp, L, side, knownSunlit);
                    int probed = 0;
                    for (int ci = 0; ci < openCands.Count && !spotsOk && mat != null && probed < 8; ci++, probed++)
                    {
                        var center = openCands[ci];
                        yield return StartCoroutine(Probe(b, $"moving_shadow_probe{ci + 1}", center, p0, 11f));
                        spotsOk = ProbeSearch(b, center, 5f, g =>
                                      GroundAt(b, g + side * 3f, out var h) && Mathf.Abs(h.y - g.y) < 0.4f &&
                                      ProbeSunlit(g) && ProbeSunlit(h) && ProbeSunlit(g + side * 1.5f) && SunRayClear(g, L) && SunRayClear(h, L),
                                  out g1);
                        if (spotsOk) GroundAt(b, g1 + side * 3f, out g2);
                        else Log($"moving-shadow probe {ci + 1} around {center}: no two sunlit spots 3 m apart; next");
                    }
                    if (spotsOk)
                    {
                        cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        cube.name = "F45 autotest shadow cube";
                        Destroy(cube.GetComponent<Collider>());
                        cube.layer = 3;
                        cube.transform.localScale = new Vector3(1f, 1f, 1f);
                        cube.GetComponent<MeshRenderer>().sharedMaterial = mat;
                        float hgt = 1.6f;
                        var c1 = g1 + L * (hgt / Mathf.Max(0.2f, L.y));
                        yield return StartCoroutine(SetGraphics("High", false, p0));
                        var camPos = (g1 + g2) * 0.5f + new Vector3(-L.x, 0f, -L.z).normalized * 4f + Vector3.up * 3f;
                        var look = (g1 + g2) * 0.5f;
                        var rd = new double[4];
                        for (int k = 0; k < 2; k++)
                        {
                            cube.transform.position = k == 0 ? c1 : c1 + side * 3f;
                            yield return null; yield return null;
                            readings = new List<(string, List<Vector3>)> { ("first spot", new List<Vector3> { g1 }), ("second spot", new List<Vector3> { g2 }) };
                            yield return StartCoroutine(Picture(b, $"moving_shadow_{k + 1}", camPos, look, 60f));
                            readings = null;
                            lastReadings.TryGetValue("first spot", out rd[k * 2]); lastReadings.TryGetValue("second spot", out rd[k * 2 + 1]);
                        }
                        Check("a moving object's shadow moves with it", rd[0] > 0 && rd[1] > 0 && rd[2] > 0 && rd[3] > 0 && rd[0] < 0.8 * rd[1] && rd[3] < 0.8 * rd[2],
                              $"cube 1.6 m up along the sun ray over {g1}, then moved 3 m to {g1 + side * 3f}: first picture first/second spot {rd[0]:F1}/{rd[1]:F1}, second picture {rd[2]:F1}/{rd[3]:F1} (pass: the spot under the cube's shadow under 0.8 x the other, in both)");
                    }
                    else Check("a moving object's shadow moves with it", false, mat == null ? "no level material for the test cube" : $"no pair of sunlit spots 3 m apart near the spawn ({openCands.Count} candidate(s) probed)");
                }
                else Log($"shadow pictures skipped: {(sun == null ? "no sun" : "night: H3VR's night has no sun shadows (Lighting.NightMoonShadows is off)")}");

                // ---- ambient occlusion: a crevice (ground against a box) darkens, open flat ground does not. 3.4: by day
                // only; at night (H3VR's ambient, 0-1/255 off the lamp) nothing is readable and a 7 % darkening of a
                // 5/255 pool is below one level, so the night checks only that the pass draws
                if (F45Shading.AoAvailable && night)
                {
                    int ao0 = F45Shading.AoDraws;
                    yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, true, p0, 8));
                    int ao1 = F45Shading.AoDraws;
                    yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, false, p0));
                    // 3.8.6: by night AO is not drawn at all (no visible effect: 3.8.5 measured 0.00/255 mean at the lamp, no
                    // pixel over 4/255, for 0.55 ms); the option stays for the day level
                    Check("ambient occlusion not drawn by night (nothing for it to darken; the option applies to the day level)", ao1 == ao0 && !F45Shading.AoOn,
                          $"AO passes drawn in 8 frames with the option on: {ao1 - ao0}; shading: {F45Shading.Status}");
                }
                else if (F45Shading.AoAvailable)
                {
                    var mat = b.OpaqueMaterial();
                    // where to put the box: open ground whose box spot, readings, and camera spot have no canopy over them
                    // (by day the probe shows it; round 3 put the box under a pine whose low boughs filled the view)
                    var side2 = Vector3.Cross(Vector3.up, new Vector3(L.x, 0f, L.z).normalized).normalized;
                    if (side2.sqrMagnitude < 0.5f) side2 = Vector3.right;
                    Vector3 k1 = sp; bool aoSpot = false;
                    var f2 = -side2; var lat = Vector3.Cross(Vector3.up, f2);
                    if (mat != null && !(shadowsHere && F45Shading.ShadowsAvailable))
                    {
                        // night (no sun shadows to probe with): the first open-ground candidate, as before
                        var nc = OpenGroundCandidates(b, sp, L, side2, 1);
                        if (nc.Count > 0) { k1 = nc[0]; aoSpot = true; }
                    }
                    else if (mat != null)
                    {
                        // by day: the box spot, the crevice and open readings, and the camera's spot all under open sky, and
                        // nothing standing where the box goes; each probe's area (3 m around its center) is searched
                        var aoCands = ProbeCenters(b, sp, L, side2, knownSunlit);
                        for (int ci = 0; ci < aoCands.Count && !aoSpot && ci < 8; ci++)
                        {
                            var center = aoCands[ci];
                            yield return StartCoroutine(Probe(b, $"ao_probe{ci + 1}", center + f2 * 2f, p0, 13f));
                            aoSpot = ProbeSearch(b, center, 3f, k =>
                                         ProbeSunlit(k + f2 * 0.8f) && ProbeSunlit(k + f2 * 2.5f) && ProbeSunlit(k + f2 * 4.5f) &&
                                         ProbeSunlit(k + f2 * 2.5f + lat) && ProbeSunlit(k + f2 * 2.5f - lat) && ProbeSunlit(k + f2 * 3.5f) &&
                                         !Physics.CheckSphere(k + Vector3.up * 0.9f, 0.7f, ~0, QueryTriggerInteraction.Ignore),   // clear of the ground by 0.2 m
                                     out k1);
                            if (!aoSpot) Log($"AO probe {ci + 1} around {center}: no open spot for the box and its readings; next");
                        }
                    }
                    if (mat != null && aoSpot)
                    {
                        if (cube == null)
                        {
                            cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                            cube.name = "F45 autotest AO cube";
                            Destroy(cube.GetComponent<Collider>());
                            cube.layer = 3;
                            cube.GetComponent<MeshRenderer>().sharedMaterial = mat;
                        }
                        cube.transform.position = k1 + Vector3.up * 0.49f;
                        cube.transform.rotation = Quaternion.LookRotation(side2, Vector3.up);
                        var face = -side2;     // the cube's face toward the camera side
                        var along = side2.sqrMagnitude > 0 ? Vector3.Cross(Vector3.up, face).normalized : Vector3.right;
                        // five points along the base of that face, 5 cm out; six open points 2.5-3.5 m out, spread sideways
                        var crevices = new List<Vector3>();
                        foreach (float t in new[] { -0.3f, -0.15f, 0f, 0.15f, 0.3f }) crevices.Add(k1 + face * 0.55f + along * t + Vector3.up * 0.01f);
                        var opens = new List<Vector3>();
                        foreach (float t in new[] { -1f, 0f, 1f })
                            foreach (float r in new[] { 2.5f, 3.5f })
                            {
                                var o = k1 + face * r + along * t;
                                if (b.GroundBelow(o, out var oy)) o.y = oy + 0.01f;
                                opens.Add(o);
                            }
                        var camPos = k1 + face * 4.5f + Vector3.up * 2.2f;
                        var look = k1 + face * 1.5f;
                        var vals = new Dictionary<bool, double[]>();
                        foreach (var ao in new[] { false, true })
                        {
                            yield return StartCoroutine(SetGraphics(F45Graphics.ShadowOffName, ao, p0));
                            readings = new List<(string, List<Vector3>)>();
                            for (int i = 0; i < crevices.Count; i++) readings.Add(($"crevice {i + 1}", new List<Vector3> { crevices[i] }));
                            for (int i = 0; i < opens.Count; i++) readings.Add(($"open {i + 1}", new List<Vector3> { opens[i] }));
                            yield return StartCoroutine(Picture(b, $"ao_{(ao ? "on" : "off")}", camPos, look, 55f));
                            readings = null;
                            var v = new double[crevices.Count + opens.Count];
                            for (int i = 0; i < crevices.Count; i++) lastReadings.TryGetValue($"crevice {i + 1}", out v[i]);
                            for (int i = 0; i < opens.Count; i++) lastReadings.TryGetValue($"open {i + 1}", out v[crevices.Count + i]);
                            vals[ao] = v;
                        }
                        double Median(IEnumerable<double> xs) { var l = xs.Where(x => x > 0).OrderBy(x => x).ToList(); return l.Count == 0 ? -1 : l[l.Count / 2]; }
                        var ratios = Enumerable.Range(0, crevices.Count + opens.Count).Select(i => vals[false][i] > 0 && vals[true][i] > 0 ? vals[true][i] / vals[false][i] : -1).ToArray();
                        // the crevice is judged by its three darkest points: plants (no colliders, so not avoidable) can stand
                        // in front of the box's base, and a leaf in the reading window shows its own, unchanged color
                        var crevOk = ratios.Take(crevices.Count).Where(x => x > 0).OrderBy(x => x).Take(3).ToList();
                        double crev = crevOk.Count == 3 ? crevOk.Average() : -1, flat = Median(ratios.Skip(crevices.Count));
                        Check("ambient occlusion darkens a crevice and not open ground", crev > 0 && crev < 0.93 && flat > 0.97 && flat < 1.03,
                              $"box on the ground at {k1}: crevice (5 points 5 cm from its face) On/Off mean of the 3 darkest {crev:F3} (pass under 0.93), open ground (6 points 2.5-3.5 m away) median {flat:F3} (pass 0.97-1.03); " +
                              $"ratios {string.Join(" ", ratios.Select(x => x.ToString("F3")))}");
                    }
                    else Check("ambient occlusion darkens a crevice and not open ground", false, mat == null ? "no level material for the test box" : "no open spot for the box and its readings in up to 8 probed areas (see the 'AO probe' lines)");
                }

                Check("shading drew without errors", F45Shading.LastError == null && (F45Shading.ResolveDraws > 0 || !(shadowsHere || (F45Shading.AoAvailable && !night))),
                      $"shadow maps drawn {F45Shading.ShadowMapRenders}, resolves {F45Shading.ResolveDraws}, AO {F45Shading.AoDraws}, cameras skipped {F45Shading.CamerasSkipped}; last error {F45Shading.LastError ?? "none"}; {F45Shading.LastCameraInfo}; {F45Shading.StereoNote}");
            }
            finally
            {
                Application.logMessageReceived -= OnShadingLog;
                if (cube != null) Destroy(cube);
            }
            // back to what the player had
            yield return StartCoroutine(SetGraphics(s0, a0, p0));
            Check("graphics settings put back after the shading checks", F45Graphics.CfgShadow.Value == s0 && F45Graphics.CfgAo.Value == a0 && F45Graphics.CfgPost.Value == p0, F45Graphics.LastApplied);
            Check("no shader, RenderGraph, render-pass, or null-reference errors while drawing", shadingLog.Count == 0,
                  shadingLog.Count == 0 ? "none logged during the stage" : string.Join(" | ", shadingLog.Take(10)));
        }

        // H3VR's tone curve (exact grading, ACES, +0.85 EV after H3VR's contrast; the same by day and night since 3.3) as a
        // function of H3VR2's (GT) for gray, at H3VR2 levels 0, 16, ..., 224, 255: computed offline (postsim.py), Hill's ACES fit
        static readonly float[] ToneDay = { 0.0f, 21.5f, 40.4f, 59.0f, 76.8f, 93.9f, 110.6f, 127.3f, 144.5f, 160.3f, 174.0f, 185.5f, 195.2f, 204.1f, 213.5f, 253.6f };

        static double ToneMap(double level, bool night)
        {
            var t = ToneDay;
            level = Math.Max(0, Math.Min(255, level));
            if (level >= 224) return t[14] + (t[15] - t[14]) * (level - 224) / 31.0;
            int i = (int)(level / 16);
            return t[i] + (t[i + 1] - t[i]) * (level - i * 16) / 16.0;
        }

        static bool TreeName(Collider c)
        {
            string n = c.name + " " + (c.transform.parent != null ? c.transform.parent.name : "");
            return n.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("pine", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("trunk", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ground points whose sun ray hits a level object within 12 m (frames: not a tree; trees: a tree), nearest to the
        // spawn first and at least 3 m apart; geometric only (physics), so the shadow they must show is predicted
        // independently of the rendering. The probe then confirms each and finds sunlit ground next to it.
        List<(Vector3 g, string what)> ShadowCandidates(LevelBuilder b, Vector3 sp, Vector3 L, bool frames, int max)
        {
            var all = new List<(float d, Vector3 g, string what)>();
            for (int iz = -10; iz <= 40; iz++)
                for (int ix = -20; ix <= 20; ix++)
                {
                    var g = sp + new Vector3(ix, 0f, iz);
                    if (!b.GroundBelow(g, out var gy)) continue;
                    g.y = gy + 0.01f;
                    if (!Physics.Raycast(g + L * 0.05f, L, out var hit, 12f, ~0, QueryTriggerInteraction.Ignore) || hit.distance < 0.3f || !b.IsLevelCollider(hit.collider)) continue;
                    if (TreeName(hit.collider) == frames) continue;
                    all.Add(((g - sp).sqrMagnitude, g, $"{hit.collider.name} ({hit.distance:F1} m toward the sun)"));
                }
            var picked = new List<(Vector3, string)>();
            foreach (var c in all.OrderBy(x => x.d))
            {
                if (picked.Any(p => (p.Item1 - c.g).sqrMagnitude < 9f)) continue;
                picked.Add((c.g, c.what));
                if (picked.Count >= max) break;
            }
            return picked;
        }

        // the nearest ground 0.8-5 m from g that the probe shows sunlit (High/Off 0.95-1.05 there and 30 cm around it)
        // and whose sun ray is clear of colliders
        bool ProbeOpenNear(LevelBuilder b, Vector3 g, Vector3 L, out Vector3 best)
        {
            best = g;
            float bd = float.MaxValue;
            for (float dz = -5f; dz <= 5f; dz += 0.5f)
                for (float dx = -5f; dx <= 5f; dx += 0.5f)
                {
                    float d2 = dx * dx + dz * dz;
                    if (d2 < 0.64f || d2 > 25f || d2 >= bd) continue;
                    var o = g + new Vector3(dx, 0f, dz);
                    if (!b.GroundBelow(o, out var oy) || Mathf.Abs(oy + 0.01f - g.y) > 0.5f) continue;
                    o.y = oy + 0.01f;
                    if (!ProbeSunlit(o) || !ProbeSunlit(o + new Vector3(0.3f, 0f, 0f)) || !ProbeSunlit(o - new Vector3(0.3f, 0f, 0f)) ||
                        !ProbeSunlit(o + new Vector3(0f, 0f, 0.3f)) || !ProbeSunlit(o - new Vector3(0f, 0f, 0.3f))) continue;
                    if (Physics.Raycast(o + L * 0.05f, L, 300f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    bd = d2; best = o;
                }
            return bd < float.MaxValue;
        }

        // open, nearly flat ground near the spawn, here and 3 m to the side, clear of colliders toward the sun and above:
        // candidates only, at least 4 m apart; the probe decides which are really sunlit (leaves have no colliders)
        List<Vector3> OpenGroundCandidates(LevelBuilder b, Vector3 sp, Vector3 L, Vector3 side, int max)
        {
            var list = new List<Vector3>();
            for (int r = 3; r <= 35 && list.Count < max; r++)
                for (int k = 0; k < 12 && list.Count < max; k++)
                {
                    float ang = k * Mathf.PI / 6f;
                    var c = sp + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * r;
                    bool ok = true;
                    foreach (var off in new[] { Vector3.zero, side * 3f, side * 1.5f, -side * 1.5f })
                    {
                        var t = c + off;
                        if (!b.GroundBelow(t, out var ty) || Mathf.Abs(ty - sp.y) > 1.5f) { ok = false; break; }
                        t.y = ty + 0.01f;
                        if (Physics.Raycast(t + L * 0.05f, L, 300f, ~0, QueryTriggerInteraction.Ignore)) { ok = false; break; }
                        if (Physics.CheckSphere(t + Vector3.up * 1.2f, 1.1f, ~0, QueryTriggerInteraction.Ignore)) { ok = false; break; }
                    }
                    if (!ok) continue;
                    b.GroundBelow(c, out var cy);
                    var g = new Vector3(c.x, cy + 0.01f, c.z);
                    if (list.Any(x => (x - g).sqrMagnitude < 16f)) continue;
                    list.Add(g);
                }
            return list;
        }

        // after the return to the Hub: nothing of the shading or post-processing is left
        void ShadingGoneCheck()
        {
            var vols = UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Include, FindObjectsSortMode.None).Count(v => v != null && v.name.StartsWith("F45", StringComparison.Ordinal));
            Check("F45-Redux shadows, AO, and post-processing gone in the Hub",
                  !F45Shading.Hooked && F45Shading.LiveTextures == 0 && F45Shading.LiveMaterials == 0 && F45PostFx.Active == null && F45PostFx.LiveProfiles == 0 && vols == 0 &&
                  !F45PostFx.Hooked && F45PostFx.LiveMaterials == 0,
                  $"camera hooks {(F45Shading.Hooked || F45PostFx.Hooked ? "still installed" : "removed")}, shadow maps {F45Shading.LiveTextures}, materials {F45Shading.LiveMaterials + F45PostFx.LiveMaterials}, F45 volumes {vols}, profiles {F45PostFx.LiveProfiles}; shading {F45Shading.Status}");
        }
    }
}

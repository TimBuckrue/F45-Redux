// Self-test, 3.0: the "Friendly 45" Configure page and its three settings, H3VR's fog, and the far-hills picture.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Footlong.VendOS.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using ConfiguRApp = Footlong.VendOS.ConfiguR.ConfiguR;

namespace Friendly45Range
{
    public partial class Autotest
    {
        internal struct GameGraphics
        {
            public int mipLimit; public UnityEngine.ShadowQuality shadows; public float shadowDistance; public int cascades; public float urpShadowDistance; public int urpCascades;
            public bool urpMainShadows; public int rendererFeatures;
            public override string ToString() => $"mip limit {mipLimit}, Quality shadows {shadows} {shadowDistance} m {cascades} cascades, URP shadows {urpMainShadows} {urpShadowDistance} m {urpCascades} cascades, renderer features {rendererFeatures}";
            public bool Same(GameGraphics o) => mipLimit == o.mipLimit && shadows == o.shadows && Mathf.Approximately(shadowDistance, o.shadowDistance) && cascades == o.cascades &&
                                                Mathf.Approximately(urpShadowDistance, o.urpShadowDistance) && urpCascades == o.urpCascades && urpMainShadows == o.urpMainShadows && rendererFeatures == o.rendererFeatures;
        }

        internal static GameGraphics SnapGraphics()
        {
            var g = new GameGraphics
            {
                mipLimit = QualitySettings.globalTextureMipmapLimit, shadows = QualitySettings.shadows, shadowDistance = QualitySettings.shadowDistance, cascades = QualitySettings.shadowCascades,
                rendererFeatures = -1,
            };
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset u)
            {
                g.urpShadowDistance = u.shadowDistance; g.urpCascades = u.shadowCascadeCount; g.urpMainShadows = u.supportsMainLightShadows;
                try
                {
                    var data = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(u) as ScriptableRendererData[];
                    if (data != null && data.Length > 0 && data[0] != null) g.rendererFeatures = data[0].rendererFeatures.Count;
                }
                catch (Exception) { }
            }
            return g;
        }

        static GameGraphics graphicsInLevel;

        IEnumerator SettingsChecks(LevelBuilder b)
        {
            graphicsInLevel = SnapGraphics();
            // fog: H3VR's RenderSettings (Friendly45_New: ExponentialSquared 0.0003, color (0.8745, 0.8902, 0.8980);
            // Friendly45_Dark: off; no other fog: PPv2's fog runs only in deferred, H3VR renders forward)
            bool night = b.Variant == "night";
            var want = new Color(0.8745099f, 0.8901961f, 0.8980393f);
            Check("fog equals H3VR's", night ? !RenderSettings.fog
                                             : RenderSettings.fog && RenderSettings.fogMode == FogMode.ExponentialSquared && Mathf.Abs(RenderSettings.fogDensity - 0.0003f) < 1e-7f &&
                                               Mathf.Abs(RenderSettings.fogColor.r - want.r) < 0.002f && Mathf.Abs(RenderSettings.fogColor.g - want.g) < 0.002f && Mathf.Abs(RenderSettings.fogColor.b - want.b) < 0.002f,
                  $"{(night ? "H3VR: no fog" : "H3VR: ExponentialSquared 0.0003, color (0.875, 0.890, 0.898)")}; now: fog {RenderSettings.fog} {RenderSettings.fogMode} density {RenderSettings.fogDensity:G4} color {RenderSettings.fogColor}");
            var sp = b.SpawnPos;
            yield return StartCoroutine(Picture(b, "far_hills", sp + new Vector3(0f, 1.7f, 0f), sp + new Vector3(0f, 8f, 600f), 70f));

            // the settings: defaults as H3VR (High, Full Res, AO off by the user's wish)
            Log("settings: " + F45Graphics.LastApplied + "; page hook " + F45SettingsPage.HookState + "; shader bundle " + (F45Graphics.ShadersPresent ? "present" : "absent"));
            string s0 = F45Graphics.CfgShadow.Value, t0 = F45Graphics.CfgTexture.Value; bool a0 = F45Graphics.CfgAo.Value;
            Check("settings carry H3VR's option names and order (3.8: Low and Potato, the same as Turbo Potato, removed)",
                  F45Graphics.ShadowNames.SequenceEqual(new[] { "Ultra", "High", "Medium", "Turbo Potato" }) &&
                  F45Graphics.TextureNames.SequenceEqual(new[] { "Full Res", "Half Res", "Quarter Res", "Eighth Res" }) && F45Graphics.AoNames.SequenceEqual(new[] { "Off", "On" }) &&
                  (string)F45Graphics.CfgShadow.DefaultValue == "High" && (string)F45Graphics.CfgTexture.DefaultValue == "Full Res" && (bool)F45Graphics.CfgAo.DefaultValue == false &&
                  F45Graphics.PostNames.SequenceEqual(new[] { "H3VR2", "H3VR" }) && (string)F45Graphics.CfgPost.DefaultValue == "H3VR",
                  $"shadow {string.Join("/", F45Graphics.ShadowNames)} (default {F45Graphics.CfgShadow.DefaultValue}), texture {string.Join("/", F45Graphics.TextureNames)} (default {F45Graphics.CfgTexture.DefaultValue}), AO default {F45Graphics.CfgAo.DefaultValue}, " +
                  $"post-processing {string.Join("/", F45Graphics.PostNames)} (default {F45Graphics.CfgPost.DefaultValue}); now {s0}, {t0}, {a0}, {F45Graphics.CfgPost.Value}");

            // the page, when a Configure app has been opened (ConfiguR builds its pages on first open)
            var apps = Resources.FindObjectsOfTypeAll<ConfiguRApp>().Where(c => c != null && c.gameObject.scene.IsValid()).ToList();
            var page = apps.Select(F45SettingsPage.For).FirstOrDefault(p => p != null);
            if (page == null)
                Log($"settings page: no opened Configure app to check ({apps.Count} ConfiguR object(s); its pages are built when it is first opened); the rows are checked through the same setters");
            else
            {
                var tabs = page.Owner.GetType().GetProperty("PortTabs")?.GetValue(page.Owner) as IEnumerable<KeyValuePair<string, Button>>;
                int me = page.Tab.transform.GetSiblingIndex(), lastRecomp = -1;
                var order = new List<string>();
                if (tabs != null)
                    foreach (var kv in tabs.OrderBy(k => k.Value != null ? k.Value.transform.GetSiblingIndex() : -1))
                    {
                        order.Add(kv.Key);
                        if (kv.Key.StartsWith("recomp", StringComparison.Ordinal) && kv.Value != null) lastRecomp = Math.Max(lastRecomp, kv.Value.transform.GetSiblingIndex());
                    }
                bool rowsAsBundle = F45SettingsPage.RowUsable(page.Shadow) == F45Shading.ShadowsAvailable && F45SettingsPage.RowUsable(page.Ao) == F45Shading.AoAvailable && F45SettingsPage.RowUsable(page.Post);
                Check("Friendly 45 page after the Recomp pages, with its four rows (dimmed only without a usable shader bundle)",
                      me > lastRecomp && page.Rows.Select(r => r.Key).SequenceEqual(F45SettingsPage.RowOrder) && F45SettingsPage.StepText(page.Shadow) == s0 && F45SettingsPage.StepText(page.Texture) == t0 && rowsAsBundle,
                      $"tab index {me}, last Recomp tab {lastRecomp}; tabs {string.Join(", ", order)}; rows {string.Join(", ", page.Rows.Select(r => r.Key))}; shown '{F45SettingsPage.StepText(page.Shadow)}', '{F45SettingsPage.StepText(page.Texture)}', AO {page.Ao.IsOn}, post {page.Post?.IsOn}; " +
                      $"usable: shadow {F45SettingsPage.RowUsable(page.Shadow)}, AO {F45SettingsPage.RowUsable(page.Ao)}, post {F45SettingsPage.RowUsable(page.Post)} (bundle: {F45Shading.BundleState})");
            }

            // change each through the row's own path (the slider's value -> OnChange -> config) or, without a page, the config
            int texBefore = b.TexturesSkip; int ti = BigTexture(b); int w0 = TexWidth(b, ti);
            void SetShadow(int i) { if (page != null) page.Shadow.GetComponentInChildren<Slider>(true).value = i; else F45Graphics.CfgShadow.Value = F45Graphics.ShadowNames[i]; }
            void SetTexture(int i) { if (page != null) page.Texture.GetComponentInChildren<Slider>(true).value = i; else F45Graphics.CfgTexture.Value = F45Graphics.TextureNames[i]; }
            void SetAo(bool on) { if (page != null) { if (on) page.Ao.ToggleOn(); else page.Ao.ToggleOff(); } else F45Graphics.CfgAo.Value = on; }
            SetShadow(0); SetTexture(1); SetAo(true);
            yield return null; yield return null;
            int w1 = TexWidth(b, ti);
            F45Graphics.CfgShadow.ConfigFile.Reload();
            bool persisted = F45Graphics.CfgShadow.Value == "Ultra" && F45Graphics.CfgTexture.Value == "Half Res" && F45Graphics.CfgAo.Value;
            Check("settings change through the page, apply in the level, and persist",
                  persisted && b.TexturesSkip == 1 && (w0 <= 0 || w1 == Math.Max(1, w0 / 2) || w0 <= 8) && F45Graphics.LastApplied.Contains("Ultra"),
                  $"after Ultra / Half Res / On: config {F45Graphics.CfgShadow.Value}, {F45Graphics.CfgTexture.Value}, {F45Graphics.CfgAo.Value} (reloaded from {F45Graphics.CfgShadow.ConfigFile.ConfigFilePath}); " +
                  $"level textures skip {b.TexturesSkip} (was {texBefore}), first texture {w0} -> {w1} px; applied: {F45Graphics.LastApplied}; via {(page != null ? "the page's widgets" : "the config")}");
            var gNow = SnapGraphics();
            Check("the game's own graphics state untouched in the level", gNow.Same(graphicsInLevel), $"{gNow} (before the changes: {graphicsInLevel})");
            // back to what the player had
            SetShadow(Math.Max(0, Array.IndexOf(F45Graphics.ShadowNames, s0))); SetTexture(Math.Max(0, Array.IndexOf(F45Graphics.TextureNames, t0))); SetAo(a0);
            yield return null; yield return null;
            Check("settings put back", F45Graphics.CfgShadow.Value == s0 && F45Graphics.CfgTexture.Value == t0 && F45Graphics.CfgAo.Value == a0 && b.TexturesSkip == F45Graphics.TextureSkip && TexWidth(b, ti) == w0,
                  $"{F45Graphics.CfgShadow.Value}, {F45Graphics.CfgTexture.Value}, {F45Graphics.CfgAo.Value}; first texture {TexWidth(b, ti)} px");
            // 3.8: every value of every row is a real step: its picture differs from its neighbor's (so an option that does
            // nothing cannot come back). The view from 60 m up behind the range shows shadows out to 320 m, the textures,
            // and the grading. By night the sun's shadows are off at every level (H3VR's night has none), so the shadow row
            // is compared by day only
            {
                var ovFrom = new Vector3(sp.x, sp.y + 60f, sp.z - 50f); var ovTo = sp + new Vector3(0, 0, 30f);
                var steps = new List<(string row, string a, string bName, double mad, double frac, double litFrac)>();
                Color32[] prev = null; string prevName = null;
                IEnumerator Shot(string name) { yield return StartCoroutine(Picture(b, "step_" + name, ovFrom, ovTo, 65f)); }
                // 3.8.2: textures are compared up close, where their top mip is in use (from 60 m up, Full and Half Res
                // gave the same picture): the ground at arm's length below the firing point, beside the tables
                var nearFrom = sp + new Vector3(0.3f, 0.75f, 0.2f); var nearTo = sp + new Vector3(0.3f, 0f, 0.75f);
                IEnumerator ShotNear(string name) { yield return StartCoroutine(Picture(b, "step_" + name, nearFrom, nearTo, 60f)); }
                var texMem = new List<string>();
                // 3.8.5: by night the view from 60 m up is black (0.13 % of its pixels above 0), so AO and the grading are
                // compared where the night has light: the Vendo and its lamp's pool, as the night's own Vendo picture
                // frames them (by day the overview stays)
                var litFrom = ovFrom; var litTo = ovTo;
                if (night && b.Vendo != null)
                {
                    var vt = b.Vendo.transform;
                    litFrom = vt.position + vt.forward * 3.2f + Vector3.up * 1.6f; litTo = vt.position + Vector3.up * 1.1f;
                }
                IEnumerator ShotLit(string name) { yield return StartCoroutine(Picture(b, "step_" + name, litFrom, litTo, night ? 60f : 65f)); }
                void Compare(string row, string name, bool[] live = null)
                {
                    var cur = lastPixels;
                    if (prev != null && cur != null && prev.Length == cur.Length)
                    {
                        double sum = 0; int big = 0, lit = 0, litChanged = 0, n = 0;
                        for (int i = 0; i < cur.Length; i++)
                        {
                            if (live != null && live[i]) continue;
                            n++;
                            float l0 = Lum(prev[i]), l1 = Lum(cur[i]);
                            float d = Math.Abs(l1 - l0);
                            sum += d; if (d > 4f) big++;
                            // 3.8.5: in a dark (night) picture a real step is small in absolute terms: also counted, the
                            // lit pixels (8/255 or more) whose level changes by at least 5 % of itself
                            // 3.8.6: a visible change: at least 2/255 and at least 5 % of the pixel's level (3.8.5 let 1/255 count,
                            // and the night's AO passed on 0.63 % of the lit pixels with no visible change)
                            if (Math.Max(l0, l1) >= 8f) { lit++; if (d >= Math.Max(2f, 0.05f * Math.Max(l0, l1))) litChanged++; }
                        }
                        steps.Add((row, prevName, name, sum / Math.Max(1, n), (double)big / Math.Max(1, n), lit > 0 ? (double)litChanged / lit : 0));
                    }
                    prev = cur; prevName = name;
                }
                // 3.8.5: for the rows shot in the lit view: value a, value b, value a again; what differs between the two
                // pictures of a moves by itself (the Vendo's screen) and is left out (grown by 4 pixels)
                bool[] LiveMask(Color32[] a1, Color32[] a2, int w, int h)
                {
                    var m = new bool[a1.Length];
                    for (int i = 0; i < a1.Length; i++)
                        if (a1[i].r != a2[i].r || a1[i].g != a2[i].g || a1[i].b != a2[i].b)
                        {
                            int y = i / w, x = i % w;
                            for (int dy = -4; dy <= 4; dy++) for (int dx = -4; dx <= 4; dx++)
                            {
                                int yy = y + dy, xx = x + dx;
                                if (yy >= 0 && yy < h && xx >= 0 && xx < w) m[yy * w + xx] = true;
                            }
                        }
                    return m;
                }
                string sv0 = F45Graphics.CfgShadow.Value, tv0 = F45Graphics.CfgTexture.Value, pv0 = F45Graphics.CfgPost.Value; bool av0 = F45Graphics.CfgAo.Value;
                try
                {
                    if (!night && F45Shading.ShadowsAvailable)
                    {
                        prev = null;
                        foreach (var n in F45Graphics.ShadowNames)
                        {
                            F45Graphics.CfgShadow.Value = n; for (int k = 0; k < 6; k++) yield return null;
                            yield return StartCoroutine(Shot("shadow_" + n.Replace(" ", "")));
                            Compare("Shadow Quality", n);
                        }
                        F45Graphics.CfgShadow.Value = sv0;
                    }
                    prev = null;
                    foreach (var n in F45Graphics.TextureNames)
                    {
                        F45Graphics.CfgTexture.Value = n; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotNear("texture_" + n.Replace(" ", "")));
                        Compare("Texture Quality", n);
                        texMem.Add($"{n} {Texture.currentTextureMemory / 1048576} MB (the level's own {LevelTextureBytes(b) / 1048576} MB)");
                    }
                    F45Graphics.CfgTexture.Value = tv0;
                    // 3.8.6: by night AO is not drawn (AutotestShading checks that), so its row is not compared there
                    if (F45Shading.AoAvailable && !night)
                    {
                        F45Graphics.CfgAo.Value = false; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("ao_Off"));
                        var a1 = lastPixels;
                        F45Graphics.CfgAo.Value = true; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("ao_On"));
                        var bOn = lastPixels; int lw = lastW, lh = lastH;
                        F45Graphics.CfgAo.Value = false; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("ao_Off_again"));
                        var liveAo = LiveMask(a1, lastPixels, lw, lh);
                        prev = a1; prevName = "Off"; lastPixels = bOn;
                        Compare("Ambient Occlusion", "On", liveAo);
                        F45Graphics.CfgAo.Value = av0;
                    }
                    {
                        string pA = F45Graphics.PostNames[0], pB = F45Graphics.PostNames[1];
                        F45Graphics.CfgPost.Value = pA; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("post_" + pA));
                        var p1 = lastPixels;
                        F45Graphics.CfgPost.Value = pB; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("post_" + pB));
                        var pOn = lastPixels; int pw = lastW, ph = lastH;
                        F45Graphics.CfgPost.Value = pA; for (int k = 0; k < 6; k++) yield return null;
                        yield return StartCoroutine(ShotLit("post_" + pA + "_again"));
                        var livePost = LiveMask(p1, lastPixels, pw, ph);
                        prev = p1; prevName = pA; lastPixels = pOn;
                        Compare("Post Processing", pB, livePost);
                    }
                }
                finally
                {
                    F45Graphics.CfgShadow.Value = sv0; F45Graphics.CfgTexture.Value = tv0; F45Graphics.CfgAo.Value = av0; F45Graphics.CfgPost.Value = pv0;
                }
                for (int k = 0; k < 6; k++) yield return null;
                // a step is real when the mean luma difference is at least 0.05/255 or 0.1 % of the pixels change by more than 4/255
                bool allReal = steps.Count > 0 && steps.All(x => x.mad >= 0.05 || x.frac >= 0.001 || x.litFrac >= 0.005);
                Check("every value of the graphics settings is a real step (its picture differs from its neighbor's)", allReal,
                      string.Join("; ", steps.Select(x => $"{x.row} {x.a} -> {x.bName}: mean {x.mad:F2}/255, {x.frac * 100:F2} % of pixels over 4/255, {x.litFrac * 100:F2} % of the lit pixels by 2/255 and 5 % or more")) +
                      $"; {(night ? "Ambient Occlusion not compared by night (not drawn: no visible effect); Post Processing" : "AO and Post Processing")} shot {(night && b.Vendo != null ? "at the Vendo and its lamp's pool (the night's light)" : "from 60 m above the range")}, with what moves by itself left out" +
                      $"{(night ? "; Shadow Quality not compared by night (no sun shadows at any level, as in H3VR)" : "")}; texture memory (all textures loaded): {string.Join(", ", texMem)}; config entries no longer read, removed this session: {Plugin.OrphansRemoved}" +
                      $"{(F45Graphics.ShadowMappedFrom != null ? $"; the config's Shadow Quality '{F45Graphics.ShadowMappedFrom}' was read as Turbo Potato" : "")} (pass: every step at least 0.05/255 mean, or 0.1 % of pixels over 4/255, or 0.5 % of the lit pixels by 2/255 and 5 % or more)");
            }
            // shadows, SSAO, and post-processing are exercised in their own stage (AutotestShading.cs)
            Log("shadows and SSAO: shader bundle " + F45Shading.BundleState);
        }

        /// <summary>3.8.5: the level's own textures as they are now (each mip level's size for its format, summed): the
        /// figure 3.8.2 printed was the build-time total, the same at every Texture Quality value</summary>
        static long LevelTextureBytes(LevelBuilder b)
        {
            long sum = 0;
            for (int i = 0; i < b.TextureCount; i++)
            {
                var t = b.TextureAt(i);
                if (t == null) continue;
                for (int m = 0; m < t.mipmapCount; m++)
                    sum += UnityEngine.Experimental.Rendering.GraphicsFormatUtility.ComputeMipmapSize(Math.Max(1, t.width >> m), Math.Max(1, t.height >> m), t.graphicsFormat);
            }
            return sum;
        }

        static int BigTexture(LevelBuilder b)
        {
            for (int i = 0; i < b.TextureCount; i++) { var t = b.TextureAt(i); if (t != null && t.width >= 256) return i; }
            return -1;
        }

        static int TexWidth(LevelBuilder b, int i) { var t = b.TextureAt(i); return t != null ? t.width : -1; }
    }
}

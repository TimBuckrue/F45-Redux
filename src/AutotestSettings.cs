// Self-test, 3.0: the "F45-Redux" Configure page and its settings, H3VR's fog, and the far-hills picture. 4.1: Texture
// Quality is RETUBED's own; the level's world textures are checked against its mipmap limit group (WorldTextures.cs).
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

namespace F45Redux
{
    public partial class Autotest
    {
        internal struct GameGraphics
        {
            public int mipLimit, groupBias; public UnityEngine.ShadowQuality shadows; public float shadowDistance; public int cascades; public float urpShadowDistance; public int urpCascades;
            public bool urpMainShadows; public int rendererFeatures;
            public override string ToString() => $"mip limit {mipLimit}, RETUBED's texture group offset {(groupBias == int.MinValue ? "none" : groupBias.ToString())}, Quality shadows {shadows} {shadowDistance} m {cascades} cascades, URP shadows {urpMainShadows} {urpShadowDistance} m {urpCascades} cascades, renderer features {rendererFeatures}";
            public bool Same(GameGraphics o) => mipLimit == o.mipLimit && groupBias == o.groupBias && shadows == o.shadows && Mathf.Approximately(shadowDistance, o.shadowDistance) && cascades == o.cascades &&
                                                Mathf.Approximately(urpShadowDistance, o.urpShadowDistance) && urpCascades == o.urpCascades && urpMainShadows == o.urpMainShadows && rendererFeatures == o.rendererFeatures;
        }

        internal static GameGraphics SnapGraphics()
        {
            var g = new GameGraphics
            {
                mipLimit = QualitySettings.globalTextureMipmapLimit, groupBias = F45Textures.Offset(), shadows = QualitySettings.shadows, shadowDistance = QualitySettings.shadowDistance, cascades = QualitySettings.shadowCascades,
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

            // the settings: Shadow Quality default Medium (4.3, the owner; H3VR's is High), AO off by the user's wish; 4.1: no
            // Texture Quality of the mod's own
            Log("settings: " + F45Graphics.LastApplied + "; page hook " + F45SettingsPage.HookState + "; shader bundle " + (F45Graphics.ShadersPresent ? "present" : "absent"));
            string s0 = F45Graphics.CfgShadow.Value; bool a0 = F45Graphics.CfgAo.Value;
            bool noTexEntry = !F45Graphics.CfgShadow.ConfigFile.Keys.Any(k => k.Section == F45Graphics.Section && k.Key == "TextureQuality");
            Check("settings carry H3VR's option names and order (3.8: Low and Potato, the same as Turbo Potato, removed; 4.1: no Texture Quality of the mod's own)",
                  F45Graphics.ShadowNames.SequenceEqual(new[] { "Ultra", "High", "Medium", "Turbo Potato" }) && F45Graphics.AoNames.SequenceEqual(new[] { "Off", "On" }) &&
                  (string)F45Graphics.CfgShadow.DefaultValue == "Medium" && (bool)F45Graphics.CfgAo.DefaultValue == false &&
                  F45Graphics.PostNames.SequenceEqual(new[] { "H3VR2", "H3VR" }) && (string)F45Graphics.CfgPost.DefaultValue == "H3VR" && noTexEntry,
                  $"shadow {string.Join("/", F45Graphics.ShadowNames)} (default {F45Graphics.CfgShadow.DefaultValue}), AO default {F45Graphics.CfgAo.DefaultValue}, " +
                  $"post-processing {string.Join("/", F45Graphics.PostNames)} (default {F45Graphics.CfgPost.DefaultValue}); now {s0}, {a0}, {F45Graphics.CfgPost.Value}; " +
                  $"a TextureQuality entry bound: {!noTexEntry}; config entries no longer read, removed this session: {Plugin.OrphansRemoved}");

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
                Check("F45-Redux page after the Recomp pages, with its three rows (dimmed only without a usable shader bundle; 4.1: no Texture Quality row)",
                      me > lastRecomp && page.Rows.Select(r => r.Key).SequenceEqual(new[] { "Shadow Quality", "Ambient Occlusion", "Post Processing" }) && F45SettingsPage.StepText(page.Shadow) == s0 && rowsAsBundle,
                      $"tab index {me}, last Recomp tab {lastRecomp}; tabs {string.Join(", ", order)}; rows {string.Join(", ", page.Rows.Select(r => r.Key))}; shown '{F45SettingsPage.StepText(page.Shadow)}', AO {page.Ao.IsOn}, post {page.Post?.IsOn}; " +
                      $"usable: shadow {F45SettingsPage.RowUsable(page.Shadow)}, AO {F45SettingsPage.RowUsable(page.Ao)}, post {F45SettingsPage.RowUsable(page.Post)} (bundle: {F45Shading.BundleState})");
            }

            // change each through the row's own path (the slider's value -> OnChange -> config) or, without a page, the config
            void SetShadow(int i) { if (page != null) page.Shadow.GetComponentInChildren<Slider>(true).value = i; else F45Graphics.CfgShadow.Value = F45Graphics.ShadowNames[i]; }
            void SetAo(bool on) { if (page != null) { if (on) page.Ao.ToggleOn(); else page.Ao.ToggleOff(); } else F45Graphics.CfgAo.Value = on; }
            SetShadow(0); SetAo(true);
            yield return null; yield return null;
            F45Graphics.CfgShadow.ConfigFile.Reload();
            bool persisted = F45Graphics.CfgShadow.Value == "Ultra" && F45Graphics.CfgAo.Value;
            Check("settings change through the page, apply in the level, and persist",
                  persisted && F45Graphics.LastApplied.Contains("Ultra"),
                  $"after Ultra / On: config {F45Graphics.CfgShadow.Value}, {F45Graphics.CfgAo.Value} (reloaded from {F45Graphics.CfgShadow.ConfigFile.ConfigFilePath}); " +
                  $"applied: {F45Graphics.LastApplied}; via {(page != null ? "the page's widgets" : "the config")}");
            var gNow = SnapGraphics();
            Check("the game's own graphics state untouched in the level", gNow.Same(graphicsInLevel), $"{gNow} (before the changes: {graphicsInLevel})");
            // back to what the player had
            SetShadow(Math.Max(0, Array.IndexOf(F45Graphics.ShadowNames, s0))); SetAo(a0);
            yield return null; yield return null;
            Check("settings put back", F45Graphics.CfgShadow.Value == s0 && F45Graphics.CfgAo.Value == a0,
                  $"{F45Graphics.CfgShadow.Value}, {F45Graphics.CfgAo.Value}");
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
                string sv0 = F45Graphics.CfgShadow.Value, pv0 = F45Graphics.CfgPost.Value; bool av0 = F45Graphics.CfgAo.Value;
                var texSteps = new List<(string name, long world, long kept, long profiled, int rebuilt)>();
                Texture2D keptTex = null; int keptW = 0; string texWhy = null;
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
                    // 4.1: RETUBED's Texture Quality, driven through its group as RETUBED does it (offset 0..3 on the
                    // group's value), the close view as before; the world textures are made again at each step
                    texWhy = TextureGroupDrivable(b);
                    if (texWhy == null)
                    {
                        prev = null;
                        keptTex = KeptTexture(b); keptW = keptTex != null ? keptTex.width : 0;
                        for (int lv = 0; lv < TexLevelNames.Length; lv++)
                        {
                            string n = TexLevelNames[lv];
                            yield return StartCoroutine(SetTextureLevel(b, lv));
                            yield return StartCoroutine(ShotNear("texture_" + n.Replace(" ", "")));
                            Compare("Texture Quality (RETUBED's)", n);
                            texSteps.Add((n, LevelTextureBytes(b, true), LevelTextureBytes(b, false), LevelTextureProfiled(b, true), b.TextureRebuilds));
                            texMem.Add($"{n} {Texture.currentTextureMemory / 1048576} MB (the level's own {(texSteps[lv].world + texSteps[lv].kept) / 1048576} MB)");
                        }
                        yield return StartCoroutine(SetTextureLevel(b, 0));
                    }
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
                    F45Graphics.CfgShadow.Value = sv0; F45Graphics.CfgAo.Value = av0; F45Graphics.CfgPost.Value = pv0;
                    RestoreTextureGroup();
                }
                for (int k = 0; k < 6; k++) yield return null;
                // a step is real when the mean luma difference is at least 0.05/255 or 0.1 % of the pixels change by more than 4/255
                bool allReal = steps.Count > 0 && steps.All(x => x.mad >= 0.05 || x.frac >= 0.001 || x.litFrac >= 0.005);
                Check("every value of the graphics settings is a real step (its picture differs from its neighbor's)", allReal,
                      string.Join("; ", steps.Select(x => $"{x.row} {x.a} -> {x.bName}: mean {x.mad:F2}/255, {x.frac * 100:F2} % of pixels over 4/255, {x.litFrac * 100:F2} % of the lit pixels by 2/255 and 5 % or more")) +
                      $"; {(night ? "Ambient Occlusion not compared by night (not drawn: no visible effect); Post Processing" : "AO and Post Processing")} shot {(night && b.Vendo != null ? "at the Vendo and its lamp's pool (the night's light)" : "from 60 m above the range")}, with what moves by itself left out" +
                      $"{(night ? "; Shadow Quality not compared by night (no sun shadows at any level, as in H3VR)" : "")}; texture memory (all textures loaded): {string.Join(", ", texMem)}; config entries no longer read, removed this session: {Plugin.OrphansRemoved}" +
                      $"{(F45Graphics.ShadowMappedFrom != null ? $"; the config's Shadow Quality '{F45Graphics.ShadowMappedFrom}' was read as Turbo Potato" : "")} (pass: every step at least 0.05/255 mean, or 0.1 % of pixels over 4/255, or 0.5 % of the lit pixels by 2/255 and 5 % or more)");
                // 4.1: the world textures follow the group's offset, each step about a quarter of the one before (137 of
                // the 146 textures: about 486 / 122 / 30 / 8 MB; 3.8's own row gave the level 491 / 123 / 31 / 8 MB with
                // every texture in it), and the 9 protected ones (about 5 MB: the thrower panel's atlas and buttons, the
                // particle sheets, and the one-mip town picture) keep their size
                if (texWhy != null)
                    Log("textures: RETUBED's Texture Quality not driven here: " + texWhy);
                else
                {
                    bool falls = texSteps.Count == 4 && texSteps[0].world > 0;
                    for (int k = 1; k < texSteps.Count && falls; k++)
                    {
                        double r = (double)texSteps[k].world / Math.Max(1, texSteps[k - 1].world);
                        falls &= r >= 0.15 && r <= 0.35;
                    }
                    bool keptSame = keptTex != null && b.TextureAt(KeptIndex(b)) == keptTex && keptTex.width == keptW && keptTex.activeMipmapLimit == 0 &&
                                    texSteps.All(x => x.kept == texSteps[0].kept);
                    bool backFull = b.TexturesOffset == texGroupStart && LevelTextureBytes(b, true) == texSteps[0].world;
                    Check("the level's world textures follow RETUBED's Texture Quality group; a protected texture keeps its size",
                          falls && keptSame && backFull && texSteps.Last().rebuilt >= 3,
                          string.Join("; ", texSteps.Select(x => $"{x.name}: world {x.world / 1048576.0:F0} MB (Unity's count {x.profiled / 1048576.0:F0} MB), kept at full size {x.kept / 1048576.0:F1} MB")) +
                          $"; {b.WorldTextureCount} world textures of {b.TextureCount}; protected '{(keptTex != null ? keptTex.name : "none")}' {keptW} px, now {(keptTex != null ? keptTex.width + " px, limit " + keptTex.activeMipmapLimit : "-")}; " +
                          $"rebuilds {texSteps.LastOrDefault().rebuilt} (last: {b.LastTextureRebuild}); back at the start offset {texGroupStart}: {backFull} " +
                          "(pass: each step 0.15 to 0.35 of the one before, the protected texture the same object and size, the start offset back)");
                }
            }
            // shadows, SSAO, and post-processing are exercised in their own stage (AutotestShading.cs)
            Log("shadows and SSAO: shader bundle " + F45Shading.BundleState);
        }

        /// <summary>RETUBED's names for its Texture Quality steps: the group's offset 0, 1, 2, 3 above its start</summary>
        internal static readonly string[] TexLevelNames = { "Full Res", "Half Res", "Quarter Res", "Eighth Res" };
        static TextureMipmapLimitSettings? texGroupStartSettings;
        static int texGroupStart = int.MinValue;

        /// <summary>null when the test can drive RETUBED's group, else why not. RETUBED writes the group every frame while
        /// the player's own Texture Quality is not Full Res (RecompGraphics.Apply), so it is driven only from Full Res.</summary>
        static string TextureGroupDrivable(LevelBuilder b)
        {
            if (!F45Textures.Available) return "no group " + F45Textures.Group + " (" + F45Textures.State + "); the level's textures are at full size";
            if (b.TexturesOffset == int.MinValue) return "the level's textures were not made in the group (" + F45Textures.State + ")";
            int now = F45Textures.Offset();
            if (now != 0) return $"the group's offset is {now}: the player's RETUBED Texture Quality is not Full Res, and RETUBED holds it every frame (set it to Full Res for this check)";
            return null;
        }

        /// <summary>RETUBED's group at its start offset + level, as its Texture Quality row sets it; waits (up to 5 s) until
        /// the level has made its world textures again at that offset</summary>
        internal static IEnumerator SetTextureLevel(LevelBuilder b, int level)
        {
            if (!F45Textures.Available) yield break;
            if (texGroupStartSettings == null)
            {
                texGroupStartSettings = QualitySettings.GetTextureMipmapLimitSettings(F45Textures.Group);
                texGroupStart = texGroupStartSettings.Value.limitBias;
            }
            var start = texGroupStartSettings.Value;
            var want = level > 0 ? new TextureMipmapLimitSettings { limitBiasMode = TextureMipmapLimitBiasMode.OffsetGlobalLimit, limitBias = start.limitBias + level } : start;
            var now = QualitySettings.GetTextureMipmapLimitSettings(F45Textures.Group);
            if (now.limitBias != want.limitBias || now.limitBiasMode != want.limitBiasMode)
                QualitySettings.SetTextureMipmapLimitSettings(F45Textures.Group, want);
            float t0 = Time.realtimeSinceStartup;
            while (b != null && b.TexturesOffset != int.MinValue && b.TexturesOffset != want.limitBias && Time.realtimeSinceStartup - t0 < 5f) yield return null;
            for (int k = 0; k < 6; k++) yield return null;
        }

        internal static void RestoreTextureGroup()
        {
            try { if (texGroupStartSettings != null) QualitySettings.SetTextureMipmapLimitSettings(F45Textures.Group, texGroupStartSettings.Value); }
            catch (Exception) { }
            texGroupStartSettings = null;
        }

        /// <summary>the level's own textures as uploaded now (each mip level from the texture's active mipmap limit on,
        /// sized for its format, summed): world (in RETUBED's group) or the rest (kept at full size). 3.8.5's figure
        /// counted every level of every texture; 4.1: Unity keeps a texture's full size and mip count and leaves out the
        /// top levels by its active limit</summary>
        static long LevelTextureBytes(LevelBuilder b, bool world)
        {
            long sum = 0;
            for (int i = 0; i < b.TextureCount; i++)
            {
                var t = b.TextureAt(i);
                bool isWorld = b.WorldTextures != null && i < b.WorldTextures.Length && b.WorldTextures[i];
                if (t == null || isWorld != world) continue;
                int from = Math.Min(Math.Max(0, t.activeMipmapLimit), Math.Max(0, t.mipmapCount - 1));
                for (int m = from; m < t.mipmapCount; m++)
                    sum += UnityEngine.Experimental.Rendering.GraphicsFormatUtility.ComputeMipmapSize(Math.Max(1, t.width >> m), Math.Max(1, t.height >> m), t.graphicsFormat);
            }
            return sum;
        }

        /// <summary>the same textures as Unity's memory profiler counts them (for the log)</summary>
        static long LevelTextureProfiled(LevelBuilder b, bool world)
        {
            long sum = 0;
            for (int i = 0; i < b.TextureCount; i++)
            {
                var t = b.TextureAt(i);
                bool isWorld = b.WorldTextures != null && i < b.WorldTextures.Length && b.WorldTextures[i];
                if (t != null && isWorld == world) sum += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t);
            }
            return sum;
        }

        /// <summary>a protected texture to watch: the largest one not in the group (the thrower panel's atlas or a particle
        /// sheet)</summary>
        static int KeptIndex(LevelBuilder b)
        {
            int best = -1; long area = 0;
            for (int i = 0; i < b.TextureCount; i++)
            {
                var t = b.TextureAt(i);
                bool isWorld = b.WorldTextures != null && i < b.WorldTextures.Length && b.WorldTextures[i];
                if (t == null || isWorld) continue;
                long a = (long)t.width * t.height;
                if (a > area) { area = a; best = i; }
            }
            return best;
        }

        static Texture2D KeptTexture(LevelBuilder b) => b.TextureAt(KeptIndex(b));
    }
}

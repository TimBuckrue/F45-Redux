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
            Check("settings carry H3VR's option names and order",
                  F45Graphics.ShadowNames.SequenceEqual(new[] { "Ultra", "High", "Medium", "Low", "Potato", "Turbo Potato" }) &&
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
            // shadows, SSAO, and post-processing are exercised in their own stage (AutotestShading.cs)
            Log("shadows and SSAO: shader bundle " + F45Shading.BundleState);
        }

        static int BigTexture(LevelBuilder b)
        {
            for (int i = 0; i < b.TextureCount; i++) { var t = b.TextureAt(i); if (t != null && t.width >= 256) return i; }
            return -1;
        }

        static int TexWidth(LevelBuilder b, int i) { var t = b.TextureAt(i); return t != null ? t.width : -1; }
    }
}

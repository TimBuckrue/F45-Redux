// Friendly 45 Range 3.1: the graphics settings H3VR has for these levels (Shadow Quality, Texture Quality, Ambient
// Occlusion) and the choice of post-processing (Post Processing: H3VR2 or H3VR), stored in the mod's BepInEx config,
// applied only inside the Friendly 45 levels, and shown as one more page ("Friendly 45") in the game's VendOS Configure
// app, after RETUBED's Recomp pages. Shadows and ambient occlusion are drawn by Shading.cs with the mod's shader bundle;
// the post-processing choice is a URP Volume (PostFx.cs).
//
// H3VR's own values (notes\DESIGN.md, Revision 3.0; read from H3VR's globalgamemanagers, FistVR.GM.RefreshQuality,
// FistVR.PerformanceOptions, OptionsScreen_Quality and the Friendly 45 scenes' post-processing profiles):
//   Shadow Quality   = H3VR's "Select Level" (its developer note: the level "primarily effects lighting quality ...
//                      shadow distance, and shadow quality"): Ultra, High, Medium, Turbo Potato (3.8: H3VR's Low and
//                      Potato, also without shadows, were the same as Turbo Potato here and are no longer listed); default
//                      High. Shadow values per level after RefreshQuality (cascade splits forced to 0.0159/0.173/0.42,
//                      two-cascade split 0.1): see ShadowLevels.
//   Texture Quality  = Unity's masterTextureLimit (Full Res, Half Res, Quarter Res, Eighth Res). H3VR has no row for it;
//                      every H3VR level uses Full Res, so that is the default.
//   Ambient Occlusion = H3VR's "SSAO (CRAZY EXPENSIVE)" Off / On, default Off (H3VR's default too): PPv2
//                      AmbientOcclusion, Multi-scale Volumetric Obscurance, quality Medium, intensity 0.5, radius 0.25,
//                      thickness 2, ambient only, color black (profile Post_AO_Default).
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Footlong.VendOS.UI;
using UnityEngine;
using UnityEngine.UI;
using ConfiguRApp = Footlong.VendOS.ConfiguR.ConfiguR;

namespace Friendly45Range
{
    internal static class F45Graphics
    {
        internal struct ShadowLevel
        {
            public string Name; public bool On; public string Resolution; public int MapSize; public int Cascades; public float Distance;
        }

        // H3VR's quality levels (globalgamemanagers QualitySettings) as GM.RefreshQuality leaves them; MapSize is what
        // Unity 5.6's built-in pipeline uses for a directional light at that resolution setting (Low 512 ... VeryHigh 4096)
        internal static readonly ShadowLevel[] ShadowLevels =
        {
            new ShadowLevel { Name = "Ultra", On = true, Resolution = "High", MapSize = 2048, Cascades = 4, Distance = 320f },
            new ShadowLevel { Name = "High", On = true, Resolution = "High", MapSize = 2048, Cascades = 2, Distance = 160f },
            new ShadowLevel { Name = "Medium", On = true, Resolution = "Medium", MapSize = 1024, Cascades = 1, Distance = 80f },
            // 3.8: H3VR's Low and Potato are gone from the list: in H3VR they also have no real-time shadows, and in this
            // mod they drew exactly what Turbo Potato draws (no shadows; nothing else follows the level), so they were the
            // same picture at the same cost. Turbo Potato stays as the bottom step; a config holding Low or Potato reads as it
            new ShadowLevel { Name = "Turbo Potato", On = false, Resolution = "Low", MapSize = 512, Cascades = 1, Distance = 0f },
        };

        /// <summary>3.8: values no longer offered and the one each becomes (the same effect)</summary>
        internal static readonly Dictionary<string, string> RemovedShadowNames = new Dictionary<string, string> { { "Low", "Turbo Potato" }, { "Potato", "Turbo Potato" } };
        internal static string ShadowMappedFrom;
        internal static readonly Vector3 Cascade4Split = new Vector3(0.0159f, 0.173f, 0.42f);
        internal const float Cascade2Split = 0.1f;
        internal static readonly string[] ShadowNames = Array.ConvertAll(ShadowLevels, l => l.Name);
        internal static readonly string[] TextureNames = { "Full Res", "Half Res", "Quarter Res", "Eighth Res" };
        internal static readonly string[] AoNames = { "Off", "On" };
        internal static readonly string[] PostNames = { "H3VR2", "H3VR" };
        /// <summary>3.8: the level without sun shadows (H3VR's Low, Potato, and Turbo Potato; only Turbo Potato is listed)</summary>
        internal const string ShadowOffName = "Turbo Potato";
        internal const string DefaultShadow = "High", DefaultTexture = "Full Res", DefaultPost = "H3VR";

        internal static ConfigEntry<string> CfgShadow, CfgTexture, CfgPost;
        internal static ConfigEntry<bool> CfgAo, CfgNightShadows;
        internal static ConfigEntry<float> CfgDepthBias, CfgNormalBias;

        internal static void Bind(ConfigFile c)
        {
            // 3.8: a config still holding a removed value (Low, Potato) gets the value with the same effect, not the list's
            // first entry (BepInEx's AcceptableValueList would turn an unknown value into "Ultra")
            string rawShadow = RawValue(c, "Friendly 45 Settings", "ShadowQuality");
            CfgShadow = c.Bind("Friendly 45 Settings", "ShadowQuality", DefaultShadow,
                new ConfigDescription("Shadows in these levels: Ultra (4 cascades, 320 m), High (2 cascades, 160 m; H3VR's default), Medium (1 cascade, 80 m), Turbo Potato (none). H3VR's names; its Low and Potato also had no shadows and read as Turbo Potato. Also on the 'Friendly 45' page of the in-game Configure app.",
                    new AcceptableValueList<string>(ShadowNames)));
            if (rawShadow != null && RemovedShadowNames.TryGetValue(rawShadow, out var mapped))
            {
                CfgShadow.Value = mapped;
                ShadowMappedFrom = rawShadow;
                Plugin.Log.LogInfo($"[Friendly45] config: Shadow Quality '{rawShadow}' is no longer offered (it drew no shadows, the same as '{mapped}'): now '{mapped}'.");
            }
            CfgTexture = c.Bind("Friendly 45 Settings", "TextureQuality", DefaultTexture,
                new ConfigDescription("Resolution of this mod's own textures (Unity's texture quality names; H3VR uses Full Res at every level). The game's own textures are not affected.",
                    new AcceptableValueList<string>(TextureNames)));
            CfgAo = c.Bind("Friendly 45 Settings", "AmbientOcclusion", false,
                "H3VR's 'SSAO (CRAZY EXPENSIVE)' in these levels (off by default).");
            CfgPost = c.Bind("Friendly 45 Settings", "PostProcessing", DefaultPost,
                new ConfigDescription("Color grading and bloom in these levels: H3VR (H3VR's own: ACES, +1 EV, contrast -15, saturation +3, temperature +9.5, bloom) or H3VR2 (the game's own picture). Also on the 'Friendly 45' page of the in-game Configure app.",
                    new AcceptableValueList<string>(PostNames)));
            CfgNightShadows = c.Bind("Lighting", "NightMoonShadows", false,
                "Let the night level's moon (Lighting.NightMoon above 0) cast real-time shadows (H3VR's night has no moon: only its small spot light casts). Off by default.");
            CfgDepthBias = c.Bind("Debug", "ShadowDepthBiasTexels", 2.5f,
                "Sun shadow depth bias in shadow-map texels of each cascade (the equivalent of H3VR's bias 0.05; see DESIGN.md 3.1).");
            CfgNormalBias = c.Bind("Debug", "ShadowNormalBiasTexels", 1.5f,
                "Sun shadow normal bias in shadow-map texels of each cascade (the equivalent of H3VR's normal bias 0.02; see DESIGN.md 3.1).");
            CfgShadow.SettingChanged += (s, e) => Changed("Shadow Quality");
            CfgTexture.SettingChanged += (s, e) => Changed("Texture Quality");
            CfgAo.SettingChanged += (s, e) => Changed("Ambient Occlusion");
            CfgPost.SettingChanged += (s, e) => Changed("Post Processing");
            CfgNightShadows.SettingChanged += (s, e) => Changed("Night moon shadows");
        }

        /// <summary>a key's value as written in the config file (null when absent), read before BepInEx clamps it</summary>
        static string RawValue(ConfigFile c, string section, string key)
        {
            try
            {
                string path = c.ConfigFilePath;
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
                string sec = "";
                foreach (var raw in System.IO.File.ReadAllLines(path))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]")) { sec = line.Substring(1, line.Length - 2).Trim(); continue; }
                    if (sec != section || line.StartsWith("#") || !line.Contains("=")) continue;
                    if (line.Substring(0, line.IndexOf('=')).Trim() == key) return line.Substring(line.IndexOf('=') + 1).Trim();
                }
            }
            catch (Exception) { }
            return null;
        }

        internal static int ShadowIndex => Math.Max(0, Array.IndexOf(ShadowNames, CfgShadow?.Value ?? DefaultShadow));
        internal static int TextureSkip => Math.Max(0, Array.IndexOf(TextureNames, CfgTexture?.Value ?? DefaultTexture));
        internal static bool Ao => CfgAo != null && CfgAo.Value;
        internal static bool H3vrPost => (CfgPost?.Value ?? DefaultPost) == "H3VR";
        internal static bool NightShadows => CfgNightShadows != null && CfgNightShadows.Value;
        internal static float DepthBiasTexels => CfgDepthBias != null ? Mathf.Max(0f, CfgDepthBias.Value) : 2.5f;
        internal static float NormalBiasTexels => CfgNormalBias != null ? Mathf.Max(0f, CfgNormalBias.Value) : 1.5f;

        /// <summary>the mod's shader bundle loaded and every shader in it supported here (F45Shading.Load logs why not);
        /// Shadow Quality and Ambient Occlusion are dimmed otherwise</summary>
        internal static bool ShadersPresent => F45Shading.ShadowsAvailable || F45Shading.AoAvailable;

        internal static string LastApplied = "not applied";
        internal static readonly List<string> Log = new List<string>();

        static void Changed(string what)
        {
            F45SettingsPage.RefreshAll();
            var b = LevelBuilder.Current;
            if (b != null && b.Built) Apply(b, what + " changed in the level");
        }

        /// <summary>applied when the level is built (textures at their creation; the rest here) and when a setting changes
        /// in the level. The game's own settings are never changed: the shading passes, their textures, and the
        /// post-processing volume exist only while the level is up (LevelBuilder removes them on exit).</summary>
        internal static void Apply(LevelBuilder b, string why)
        {
            var sh = ShadowLevels[ShadowIndex];
            int replaced = 0;
            if (b != null && b.TexturesSkip != TextureSkip) replaced = b.RebuildTextures(TextureSkip);
            string shading, post;
            try { shading = F45Shading.Apply(b); } catch (Exception e) { shading = "failed: " + e.Message; Plugin.Log.LogError("[Friendly45] shading: " + e); }
            try { post = F45PostFx.Apply(b); } catch (Exception e) { post = "failed: " + e.Message; Plugin.Log.LogError("[Friendly45] post-processing: " + e); }
            LastApplied = $"{why}: Shadow Quality {sh.Name} (H3VR: {(sh.On ? $"realtime shadows, resolution {sh.Resolution} ({sh.MapSize}), {sh.Cascades} cascade(s), {sh.Distance} m" : "no realtime shadows")}), " +
                          $"Texture Quality {TextureNames[TextureSkip]} ({(b != null ? b.TexturesSkip : TextureSkip)} top mip level(s) left out{(replaced > 0 ? $", {replaced} textures uploaded again" : "")}), " +
                          $"Ambient Occlusion {(Ao ? "On" : "Off")}, Post Processing {CfgPost?.Value ?? DefaultPost}; drawing: {shading}; post-processing: {post}";
            Log.Add(LastApplied);
            Plugin.Log.LogInfo("[Friendly45] settings: " + LastApplied);
        }
    }

    /// <summary>The "Friendly 45" page of the VendOS Configure app. RETUBED's ConfiguR raises PortPagesRequested after its
    /// own tabs and rows exist (RETUBED's Recomp pages use the same hook); the page is made from ConfiguR's own tab
    /// button and row prefabs (PortAddPage / PortAddRow), exactly as RETUBED's RecompPage does. All of that is reached by
    /// reflection: a RETUBED without the hook just has no page (the settings stay in the BepInEx config), and any failure
    /// is logged and leaves the menu as it was.</summary>
    internal static class F45SettingsPage
    {
        internal const string Key = "friendly45";
        internal const string Title = "Friendly 45";
        internal const string RowShadow = "Shadow Quality", RowTexture = "Texture Quality", RowAo = "Ambient Occlusion", RowPost = "Post Processing";
        internal static readonly string[] RowOrder = { RowShadow, RowTexture, RowAo, RowPost };
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly FieldInfo valueText = typeof(FreeVendOSSlider).GetField("_valueText", Any);

        internal sealed class Page
        {
            public ConfiguRApp Owner; public Button Tab;
            public FreeVendOSSlider Shadow, Texture; public VendOSToggle Ao, Post;
            public readonly List<KeyValuePair<string, Component>> Rows = new List<KeyValuePair<string, Component>>();
            public bool Alive => Owner != null && Tab != null;
        }

        internal static readonly List<Page> Pages = new List<Page>();
        internal static string HookState = "not installed";
        static bool refreshing;

        internal static void Install()
        {
            try
            {
                var ev = typeof(ConfiguRApp).GetEvent("PortPagesRequested", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) { HookState = "this RETUBED's Configure app has no page hook (PortPagesRequested): settings in the BepInEx config only"; return; }
                var h = Delegate.CreateDelegate(ev.EventHandlerType, typeof(F45SettingsPage).GetMethod(nameof(Build), BindingFlags.NonPublic | BindingFlags.Static));
                ev.RemoveEventHandler(null, h);
                ev.AddEventHandler(null, h);
                HookState = "installed";
            }
            catch (Exception e) { HookState = "not installed: " + e.Message; }
            Plugin.Log.LogInfo("[Friendly45] settings page hook: " + HookState);
        }

        static object Call(object o, string name, params object[] a)
        {
            var m = o.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
            if (m == null) throw new MissingMethodException("ConfiguR." + name);
            return m.Invoke(o, a);
        }

        static T Prop<T>(object o, string name) where T : class
            => o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o) as T;

        static T AddRow<T>(ConfiguRApp c, T prefab) where T : Component
        {
            var m = typeof(ConfiguRApp).GetMethod("PortAddRow", BindingFlags.Public | BindingFlags.Instance);
            if (m == null || prefab == null) throw new MissingMethodException("ConfiguR.PortAddRow or its prefab");
            return (T)m.MakeGenericMethod(typeof(T)).Invoke(c, new object[] { Key, prefab });
        }

        internal static Page For(ConfiguRApp c)
        {
            foreach (var p in Pages) if (p.Owner == c && p.Alive) return p;
            return null;
        }

        static void Build(ConfiguRApp c)
        {
            try
            {
                Pages.RemoveAll(x => !x.Alive);
                if (c == null || For(c) != null) return;
                var p = new Page { Owner = c };
                p.Tab = Call(c, "PortAddPage", Key, Title) as Button;
                if (p.Tab == null) throw new MissingMethodException("ConfiguR.PortAddPage returned no tab");
                p.Tab.gameObject.AddComponent<F45TabOrder>().Owner = c;
                var free = Prop<FreeVendOSSlider>(c, "PortFreeSliderPrefab");
                var toggle = Prop<VendOSToggle>(c, "PortTogglePrefab");
                p.Shadow = StepRow(p, c, free, RowShadow, F45Graphics.ShadowNames, () => F45Graphics.ShadowIndex, i => F45Graphics.CfgShadow.Value = F45Graphics.ShadowNames[i]);
                p.Texture = StepRow(p, c, free, RowTexture, F45Graphics.TextureNames, () => F45Graphics.TextureSkip, i => F45Graphics.CfgTexture.Value = F45Graphics.TextureNames[i]);
                var t = AddRow(c, toggle);
                t.SetValues(RowAo, F45Graphics.AoNames[0], F45Graphics.AoNames[1], () => F45Graphics.Ao ? 1f : 0f);
                t.OnChange.AddListener(on => { if (!refreshing && F45Graphics.Ao != on) F45Graphics.CfgAo.Value = on; });
                p.Ao = t;
                p.Rows.Add(new KeyValuePair<string, Component>(RowAo, t));
                var pt = AddRow(c, toggle);
                pt.SetValues(RowPost, F45Graphics.PostNames[0], F45Graphics.PostNames[1], () => F45Graphics.H3vrPost ? 1f : 0f);
                pt.OnChange.AddListener(on => { if (!refreshing && F45Graphics.H3vrPost != on) F45Graphics.CfgPost.Value = F45Graphics.PostNames[on ? 1 : 0]; });
                p.Post = pt;
                p.Rows.Add(new KeyValuePair<string, Component>(RowPost, pt));
                Pages.Add(p);
                UpdateStates(p);
                Plugin.Log.LogInfo($"[Friendly45] settings page '{Title}' added to Configure on '{c.name}' ({p.Rows.Count} rows; shader bundle: {F45Shading.BundleState})");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Friendly45] settings page not added (the menu is unchanged; the settings stay in the BepInEx config): " + (e.InnerException ?? e).Message);
            }
        }

        // a list row as RETUBED's StepRow: the game's FreeVendOSSlider in whole steps 0..n-1, its value read-out showing the name
        static FreeVendOSSlider StepRow(Page p, ConfiguRApp c, FreeVendOSSlider prefab, string name, string[] labels, Func<int> get, Action<int> set)
        {
            var r = AddRow(c, prefab);
            r.RoundToInt = true;
            var slider = r.GetComponentInChildren<Slider>(true);
            if (slider != null)
            {
                slider.wholeNumbers = true;
                slider.onValueChanged.AddListener(_ => ShowStep(r, labels));
            }
            r.SetOptions(name, 0f, labels.Length - 1, () => get());
            ShowStep(r, labels);
            r.OnChange.AddListener(v =>
            {
                if (refreshing) return;
                int i = Mathf.Clamp(Mathf.RoundToInt(v), 0, labels.Length - 1);
                if (i != get()) set(i);
            });
            p.Rows.Add(new KeyValuePair<string, Component>(name, r));
            return r;
        }

        static void ShowStep(FreeVendOSSlider r, string[] labels)
        {
            var slider = r != null ? r.GetComponentInChildren<Slider>(true) : null;
            if (slider == null) return;
            var tmp = valueText?.GetValue(r) as Component;
            tmp?.GetType().GetProperty("text")?.SetValue(tmp, labels[Mathf.Clamp(Mathf.RoundToInt(slider.value), 0, labels.Length - 1)]);
        }

        /// <summary>the label a step row shows (self-test)</summary>
        internal static string StepText(FreeVendOSSlider r)
        {
            var tmp = r != null ? valueText?.GetValue(r) as Component : null;
            return tmp != null ? tmp.GetType().GetProperty("text")?.GetValue(tmp) as string : null;
        }

        internal static void RefreshAll()
        {
            Pages.RemoveAll(x => !x.Alive);
            if (refreshing) return;
            refreshing = true;
            try
            {
                foreach (var p in Pages)
                {
                    foreach (var kv in p.Rows) kv.Value.GetType().GetMethod("RefreshValue", Any)?.Invoke(kv.Value, null);
                    ShowStep(p.Shadow, F45Graphics.ShadowNames);
                    ShowStep(p.Texture, F45Graphics.TextureNames);
                    UpdateStates(p);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] settings page refresh: " + e.Message); }
            finally { refreshing = false; }
        }

        // rows whose effect needs the shader bundle are dimmed and not interactable when it is absent, does not load, or
        // a shader in it is not supported here (RETUBED's own inapplicable-row look: CanvasGroup, alpha 0.35); the reason
        // is in the log ("shader bundle: ...")
        static void UpdateStates(Page p)
        {
            Dim(p.Shadow, F45Shading.ShadowsAvailable);
            Dim(p.Ao, F45Shading.AoAvailable);
        }

        static void Dim(Component w, bool on)
        {
            if (w == null) return;
            var g = w.GetComponent<CanvasGroup>() ?? w.gameObject.AddComponent<CanvasGroup>();
            g.interactable = on; g.blocksRaycasts = on; g.alpha = on ? 1f : 0.35f;
        }

        /// <summary>whether a row is shown usable (self-test)</summary>
        internal static bool RowUsable(Component w)
        {
            var g = w != null ? w.GetComponent<CanvasGroup>() : null;
            return w != null && (g == null || (g.interactable && g.alpha > 0.9f));
        }
    }

    /// <summary>keeps the "Friendly 45" tab after every RETUBED "Recomp" tab, whichever order the pages were added in
    /// (the PSVR2 tab can appear later)</summary>
    internal class F45TabOrder : MonoBehaviour
    {
        internal ConfiguRApp Owner;
        float next;

        void OnEnable() { next = 0f; Place(); }
        void LateUpdate() { if (Time.unscaledTime >= next) { next = Time.unscaledTime + 0.5f; Place(); } }

        internal void Place()
        {
            try
            {
                var tabs = Owner != null ? Owner.GetType().GetProperty("PortTabs")?.GetValue(Owner) as IEnumerable<KeyValuePair<string, Button>> : null;
                if (tabs == null) return;
                int last = -1;
                foreach (var kv in tabs)
                    if (kv.Value != null && kv.Key != null && kv.Key.StartsWith("recomp", StringComparison.Ordinal) && kv.Value.transform.parent == transform.parent)
                        last = Math.Max(last, kv.Value.transform.GetSiblingIndex());
                int me = transform.GetSiblingIndex();
                if (last >= 0 && me < last) transform.SetSiblingIndex(last);
            }
            catch (Exception) { }
        }
    }
}

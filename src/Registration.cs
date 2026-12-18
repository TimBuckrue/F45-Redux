// Registers the two levels with H3VR2's content system so the Hub lists them like the game's own sandbox levels.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Footlong;
using Footlong.Content;
using UnityEngine;

namespace F45Redux
{
    internal static class Registration
    {
        // the borrowed scene: Sandbox_IndoorRange (its SceneDef guid; footlong.base catalog -> footlong.base_Sandbox_IndoorRange)
        internal const string BorrowedGuid = "9970b863e61673f4cb1a96a8180fdb72";
        // the content ids (the module, RefIds, and def names) keep the mod's old name: scene saves refer to the levels by them
        internal const string Module = "friendly45.retubed";
        internal const string SandboxModeRef = "extref://footlong.base/GameMode/Sandbox";
        internal static readonly string[] Variants = { "day", "night" };

        internal static readonly Dictionary<string, SceneDef> Defs = new Dictionary<string, SceneDef>();
        internal static readonly Dictionary<string, string> GuidOf = new Dictionary<string, string>();
        internal static int Registrations;
        internal static string LastError;

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        internal static void Hook()
        {
            // invoked at once if the content system is already up, and again after every re-initialization
            ContentLoadManager.InitializationComplete += Register;
        }

        internal static string RefIdOf(string variant) => "extref://" + Module + "/Scene/Friendly45_" + (variant == "day" ? "Day" : "Night");

        static string MakeGuid(string variant)
        {
            using (var md5 = MD5.Create())
            {
                // from the GUID of 1.0 to 4.1, kept in 4.2: the vault matches scene saves by these guids
                var b = md5.ComputeHash(Encoding.UTF8.GetBytes(OldName.Guid + "/" + variant));
                var sb = new StringBuilder();
                foreach (var x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        static object StaticField(Type t, string name)
        {
            var f = t.GetField(name, Any);
            if (f == null) throw new MissingFieldException(t.FullName, name);
            return f.GetValue(null);
        }

        static void SetField(object o, string name, object value)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, Any);
                if (f != null) { f.SetValue(o, value); return; }
            }
            throw new MissingFieldException(o.GetType().FullName, name);
        }

        static void Register()
        {
            try
            {
                var cl = typeof(ContentLoadManager);
                var byType = (Dictionary<Type, List<ReferencableAsset>>)StaticField(cl, "ReferencableAssetsByType");
                var byExt = (Dictionary<string, ReferencableAsset>)StaticField(cl, "ReferencableAssetsByExtRef");
                var byGuid = (IDictionary)StaticField(cl, "AssetsByGuid");
                if (!byGuid.Contains(BorrowedGuid))
                {
                    LastError = "the Indoor Range scene (" + BorrowedGuid + ") is not in the content catalog";
                    Plugin.Log.LogError("[F45] cannot register the levels: " + LastError);
                    BuildingTile.Fail(Problem.NotStarted);     // 4.3.1: the Hub's tile says so, until a registration succeeds
                    return;
                }
                var sandbox = ExternalReference<GameModeDef>.Create(SandboxModeRef).GetAsset();
                if (sandbox == null)
                {
                    LastError = "no Sandbox game mode (" + SandboxModeRef + ")";
                    Plugin.Log.LogError("[F45] cannot register the levels: " + LastError);
                    BuildingTile.Fail(Problem.NotStarted);
                    return;
                }
                if (!byType.TryGetValue(typeof(SceneDef), out var list))
                {
                    list = new List<ReferencableAsset>();
                    byType.Add(typeof(SceneDef), list);
                }
                foreach (var v in Variants)
                {
                    if (!Plugin.Scene.levels.TryGetValue(v, out var text))
                        continue;
                    if (!Defs.TryGetValue(v, out var def) || def == null)
                    {
                        def = ScriptableObject.CreateInstance<SceneDef>();
                        def.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        def.name = "Friendly45_" + v;
                        GuidOf[v] = MakeGuid(v);
                        SetField(def, "_sceneGuid", GuidOf[v]);
                        SetField(def, "_name", string.IsNullOrEmpty(text.name) ? (v == "day" ? "Friendly 45 Range" : "Spooky 45 Range") : text.name);
                        SetField(def, "_description", string.IsNullOrEmpty(text.description) ? "Sandbox Scene" : text.description);
                        SetField(def, "_showInMainMenu", true);
                        SetField(def, "_icon", LoadIcon(text, v));
                        def.RefId = ExternalReference.Create(RefIdOf(v));
                        Defs[v] = def;
                    }
                    def.GameMode = sandbox;      // public setter: stores the game mode's own RefId
                    byGuid[GuidOf[v]] = byGuid[BorrowedGuid];    // same AssetLoadData: same bundle, same reference counts
                    if (!list.Contains(def)) list.Add(def);
                    byExt[def.RefId.RefId] = def;
                }
                Registrations++;
                if (BuildingTile.Problem != Problem.None) BuildingTile.End();      // 4.3.1: an earlier registration failed
                Plugin.Log.LogInfo($"[F45] registered '{Defs["day"].Name}' and '{(Defs.ContainsKey("night") ? Defs["night"].Name : "-")}' as sandbox levels (content init #{Registrations})");
                // 4.2: the Thing Flinger in the Vendo (its own errors leave the levels registered)
                VendoFlinger.Register(byType, byExt);
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Plugin.Log.LogError("[F45] registering the levels failed: " + e);
                BuildingTile.Fail(Problem.NotStarted);
            }
        }

        /// <summary>4.0: when the levels are registered after the Hub's sandbox panel was built (the first start converts
        /// them while the game runs), they are added to that panel the way its Awake adds every sandbox level: one grid
        /// item each, from the panel's own prefab, into its own container. A panel built later lists them by itself.
        /// Returns the number of panels changed, or -1 when a panel is there but could not be changed.</summary>
        internal static int AddToOpenPanels()
        {
            try
            {
                var prefabF = typeof(SandboxPanel).GetField("_sandboxGridItemPrefab", Any);
                var contF = typeof(SandboxPanel).GetField("_sandboxGridContainer", Any);
                var defF = typeof(SandboxGridItem).GetField("_sceneDef", Any);
                int changed = 0;
                foreach (var panel in UnityEngine.Object.FindObjectsByType<SandboxPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    // 4.3.1: only the Sandbox mode's panel, as its Awake lists them (4.3 added them to every panel)
                    if (panel == null || !panel.gameObject.scene.IsValid() || !BuildingTile.IsSandboxPanel(panel)) continue;
                    if (prefabF == null || contF == null || defF == null) return -1;
                    var prefab = prefabF.GetValue(panel) as SandboxGridItem;
                    var container = contF.GetValue(panel) as Transform;
                    if (prefab == null || container == null) return -1;
                    var listed = new HashSet<SceneDef>();
                    foreach (var item in container.GetComponentsInChildren<SandboxGridItem>(true))
                        if (defF.GetValue(item) is SceneDef d) listed.Add(d);
                    bool any = false;
                    foreach (var v in Variants)
                    {
                        if (!Defs.TryGetValue(v, out var def) || def == null || listed.Contains(def)) continue;
                        UnityEngine.Object.Instantiate(prefab, container).SetScene(def, panel);
                        any = true;
                    }
                    if (any) changed++;
                }
                return changed;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[F45] adding the levels to the open sandbox panel: " + e.Message);
                return -1;
            }
        }

        static Sprite LoadIcon(LevelText text, string v)
        {
            try
            {
                if (string.IsNullOrEmpty(text.thumbnail)) return null;
                var bytes = File.ReadAllBytes(Path.Combine(Plugin.CacheDir, text.thumbnail));
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "F45 thumbnail " + v };
                if (!ImageConversion.LoadImage(tex, bytes, false)) return null;
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                tex.wrapMode = TextureWrapMode.Clamp;
                var s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                s.name = "F45 " + v;
                s.hideFlags = HideFlags.DontUnloadUnusedAsset;
                return s;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[F45] thumbnail for " + v + " not loaded: " + e.Message);
                return null;
            }
        }

        internal static SceneDef CurrentSceneDef()
        {
            var t = typeof(FLSceneManager);
            var cur = t.GetField("_currentScene", Any)?.GetValue(null) as SceneDef;
            var loading = t.GetField("_loadingScene", Any)?.GetValue(null) as SceneDef;
            return loading != null ? loading : cur;
        }

        internal static string VariantOfCurrentScene()
        {
            var def = CurrentSceneDef();
            if (def == null) return null;
            foreach (var kv in Defs)
                if (kv.Value == def) return kv.Key;
            return null;
        }

        internal static string VariantOf(SceneDef def)
        {
            if (def == null) return null;
            foreach (var kv in Defs)
                if (kv.Value == def) return kv.Key;
            return null;
        }
    }
}

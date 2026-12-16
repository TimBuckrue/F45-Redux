// F45-Redux 4.3: H3VR's six flashlight attachments (src/Lights.cs) as entries of the Vendo in every sandbox level,
// beside the game's own lasers.
//
//   Listing   One ItemDef per light (extref://friendly45.retubed/Item/<H3VR's ItemID>) with an ItemSpawnerDef (H3VR's
//             DisplayName, type Attachment, the folders of the game's own rail laser Laser_Nstar), added to the content
//             system's tables as the Thing Flinger's (VendoFlinger.cs). Only once the cache is loaded and holds lights.
//   Spawning  Items.SpawnItemAsync / SpawnItem are answered for these ItemDefs only: the light is built by the scene's
//             light kit (F45LightKit: the lights' textures, materials, meshes, and sounds, and the borrowed hand pose),
//             where the Vendo asked for it, switched off, as H3VR spawns it.
//   Removing  The wrist menu's Clear Everything removes the lights no hand holds (directly, or on a held gun), as it
//             removes the game's items. Vault scene saves and the RecyclR do not take them (no SerializableObjectRoot).
//   Icon      Drawn once from the light in the Vendo's style, as the Thing Flinger's, and kept as
//             vendo_light_<ItemID>.png in the cache folder.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using SpawnerItem = Footlong.VendOS.ItemSpawner.ItemSpawnerItem;
using SpawnerItemPage = Footlong.VendOS.ItemSpawner.ItemItemSpawnerPage;

namespace F45Redux
{
    internal static class VendoLights
    {
        internal const string RefPrefix = "extref://" + Registration.Module + "/Item/Light_";
        internal const string FallbackFolderRef = "extref://footlong.base/ItemSpawnerFolder/Attachments";
        // the game's own rail lasers, whose Vendo folders the lights share (the first one found)
        internal static readonly string[] FolderFrom = { "extref://footlong.base/Laser_Nstar", "extref://footlong.base/Laser_NstarSlim",
                                                         "extref://footlong.base/Laser_OZLaser", "extref://footlong.base/Laser_Bask", "extref://footlong.base/Laser_CTracer" };
        // 4.3 fix: as the game's laser pictures (Laser_Nstar, OZLaser, Bask, CTracer, NstarSlim, read from their sprites): a
        // straight side view, upright, the emitter end to the left (the camera on the item's -X side looking along +X), lit
        // from above and the front left
        internal const float IconYaw = 90f, IconPitch = 0f;
        internal static readonly Vector3 IconKey = new Vector3(-0.4f, 0.85f, 0.35f);
        // as the Thing Flinger's 4.3 picture: a 3:1 view squeezed into the 1024 x 512 picture (the Vendo shows its pictures
        // at 3:1), the item centered at 83 % of the height and at most 92 % of the width, as the game's own items
        internal const float IconAspect = 3f, IconFill = 0.83f, IconFillWidth = 0.92f;

        internal static readonly Dictionary<string, ItemDef> Defs = new Dictionary<string, ItemDef>();          // by H3VR's ItemID
        internal static readonly Dictionary<ItemDef, LightDef> LightOf = new Dictionary<ItemDef, LightDef>();
        internal static readonly Dictionary<ItemSpawnerDef, LightDef> LightOfSpawner = new Dictionary<ItemSpawnerDef, LightDef>();
        internal static readonly Dictionary<string, Sprite> Icons = new Dictionary<string, Sprite>();
        internal static readonly Dictionary<string, string> IconStates = new Dictionary<string, string>();
        internal static readonly Dictionary<string, Vector2> IconFills = new Dictionary<string, Vector2>();   // the drawn item's share of the picture (width, height)
        internal static readonly Dictionary<string, float> IconEmitterX = new Dictionary<string, float>();
        internal static string FolderUsed;
        internal static bool Patched;
        internal static int Registrations, Spawns, SpawnFailures, Cleared;
        internal static string LastError, LastSpawn = "none";

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        internal static string RefOf(LightDef d) => RefPrefix + d.id;

        // ------------------------------------------------------------------------------------------------ patches
        /// <summary>from Plugin.Activate, after Patches.Apply. Without every patch the lights are not listed.</summary>
        internal static void Patch(Harmony h)
        {
            try
            {
                var async = AccessTools.Method(typeof(Items), nameof(Items.SpawnItemAsync), new[] { typeof(ItemDef), typeof(Vector3), typeof(Quaternion) });
                var sync = AccessTools.Method(typeof(Items), nameof(Items.SpawnItem), new[] { typeof(ItemDef), typeof(Vector3), typeof(Quaternion) });
                var setItem = AccessTools.Method(typeof(SpawnerItem), nameof(SpawnerItem.SetItem));
                var page = AccessTools.Method(typeof(SpawnerItemPage), "SetItemInternal", new[] { typeof(ItemDef) });
                var clear = AccessTools.Method(typeof(Items), nameof(Items.ClearUnequippedItems));
                if (async == null || sync == null || setItem == null || page == null || clear == null || IconField == null || PageImageField == null)
                    throw new MissingMethodException("the Vendo's spawning or listing code is not as this mod knows it");
                if (typeof(Attachment).GetField("_attachmentType", Any) == null || typeof(Attachment).GetField("_triggerColliders", Any) == null ||
                    typeof(VirtualRigidbody).GetField("_mass", Any) == null || typeof(Attachment).GetMethod("GrabPointEnabledModifier", Any) == null)
                    throw new MissingFieldException("the game's attachment code is not as this mod knows it");
                h.Patch(async, prefix: new HarmonyMethod(typeof(VendoLights), nameof(BeforeSpawnItemAsync)));
                h.Patch(sync, prefix: new HarmonyMethod(typeof(VendoLights), nameof(BeforeSpawnItem)));
                h.Patch(setItem, postfix: new HarmonyMethod(typeof(VendoLights), nameof(AfterSetItem)));
                h.Patch(page, postfix: new HarmonyMethod(typeof(VendoLights), nameof(AfterPageSetItem)));
                h.Patch(clear, postfix: new HarmonyMethod(typeof(VendoLights), nameof(AfterClearEverything)));
                Patched = true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Plugin.Log.LogWarning("[F45] the flashlights are not in the Vendo: " + e.Message);
            }
        }

        static readonly FieldInfo IconField = AccessTools.Field(typeof(SpawnerItem), "_itemIcon");
        static readonly FieldInfo PageImageField = AccessTools.Field(typeof(SpawnerItemPage), "_image");

        // ------------------------------------------------------------------------------------------------ the listing
        /// <summary>from Plugin.Activate, after Registration.Hook: registers the lights now if the content system is up,
        /// and again after every re-initialization (as the levels are)</summary>
        internal static void Hook()
        {
            ContentLoadManager.InitializationComplete += OnContentReady;
        }

        static void OnContentReady()
        {
            try
            {
                var cl = typeof(ContentLoadManager);
                var byType = (Dictionary<Type, List<ReferencableAsset>>)cl.GetField("ReferencableAssetsByType", Any)?.GetValue(null);
                var byExt = (Dictionary<string, ReferencableAsset>)cl.GetField("ReferencableAssetsByExtRef", Any)?.GetValue(null);
                if (byType == null || byExt == null) throw new MissingFieldException("the content system's tables are not as this mod knows them");
                Register(byType, byExt);
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Plugin.Log.LogError("[F45] adding the flashlights to the Vendo failed: " + e);
            }
        }

        /// <summary>after every content initialization (OnContentReady)</summary>
        internal static void Register(Dictionary<Type, List<ReferencableAsset>> byType, Dictionary<string, ReferencableAsset> byExt)
        {
            if (!Patched) return;
            try
            {
                if (!F45Lights.LoadDoc())
                {
                    LastError = F45Lights.DocError;
                    RestoreFolderName();
                    Plugin.Log.LogInfo("[F45] the flashlights are not in the Vendo: " + LastError);
                    return;
                }
                var folders = Folders(out string from);
                if (!byType.TryGetValue(typeof(ItemDef), out var list)) { list = new List<ReferencableAsset>(); byType.Add(typeof(ItemDef), list); }
                foreach (var d in F45Lights.Doc.lights)
                {
                    if (!Defs.TryGetValue(d.id, out var def) || def == null)
                    {
                        def = MakeDef(d);
                        Defs[d.id] = def;
                        LightOf[def] = d;
                        LightOfSpawner[def.GetProperty<ItemSpawnerDef>()] = d;
                    }
                    SetField(def.GetProperty<ItemSpawnerDef>(), "_folders", folders);
                    if (!list.Contains(def)) list.Add(def);
                    byExt[RefOf(d)] = def;
                    if (!Icons.ContainsKey(d.id)) LoadIcon(d);
                }
                bool rebuilt = false;
                var all = ItemDb.GetAllItems();
                if (Defs.Values.Any(x => !all.Contains(x)))
                {
                    var regen = typeof(ItemDb).GetMethod("RegenerateDb", Any);
                    if (regen == null) throw new MissingMethodException("ItemDb.RegenerateDb");
                    regen.Invoke(null, null);
                    rebuilt = true;
                }
                Registrations++;
                RenameFolder(folders.Length > 0 ? folders[0].GetAsset() : null);
                Plugin.Log.LogInfo($"[F45] {Defs.Count} flashlights are in the Vendo ({from}){(rebuilt ? "; the item list was rebuilt" : "")}: {string.Join(", ", F45Lights.Doc.lights.Select(l => l.name).ToArray())}");
            }
            catch (Exception e)
            {
                LastError = e.Message;
                RestoreFolderName();
                Plugin.Log.LogError("[F45] adding the flashlights to the Vendo failed: " + e);
            }
        }

        // ------------------------------------------------------------------------------------------------ the folder's name
        // 4.3 fix (the owner's request): the game's laser folder ("Laser Aiming Device") is shown as "Lasers and Lights"
        // while the lights are in it. The Vendo's folder provider asks the folder for its name each time it shows it (the
        // tree, the breadcrumbs, the page titles: ItemSpawnerFolderProvider.Directory.Name): the localized name when the
        // folder has a localization term, else its plain _name. The term is emptied and _name set, on the folder asset
        // in memory only; its RefId, parent, and everything saves use are untouched. Put back when the lights go.
        internal const string FolderShownName = "Lasers and Lights";
        internal static ItemSpawnerFolder RenamedFolder;
        static string oldFolderName;
        static object oldFolderLoc;
        internal static string FolderNameNote = "not renamed";
        static readonly FieldInfo FolderNameField = typeof(ItemSpawnerFolder).GetField("_name", Any);
        static readonly FieldInfo FolderLocField = typeof(ItemSpawnerFolder).GetField("_localizedName", Any);

        static void RenameFolder(ItemSpawnerFolder f)
        {
            try
            {
                if (f == null || FolderNameField == null || FolderLocField == null) { FolderNameNote = "the lasers' folder is not as this mod knows it"; return; }
                if (RenamedFolder == f) return;
                RestoreFolderName();
                oldFolderName = (string)FolderNameField.GetValue(f);
                oldFolderLoc = FolderLocField.GetValue(f);
                var shownBefore = ShownName(f);
                FolderLocField.SetValue(f, Activator.CreateInstance(FolderLocField.FieldType));      // no term: the plain name is shown
                FolderNameField.SetValue(f, FolderShownName);
                RenamedFolder = f;
                FolderNameNote = $"'{shownBefore}' ({f.RefId.RefId}, name '{oldFolderName}') is shown as '{FolderShownName}'";
                Plugin.Log.LogInfo("[F45] the Vendo's laser folder " + FolderNameNote);
            }
            catch (Exception e) { FolderNameNote = "renaming failed: " + e.Message; Plugin.Log.LogWarning("[F45] the Vendo's laser folder: " + FolderNameNote); }
        }

        internal static void RestoreFolderName()
        {
            if (RenamedFolder == null) return;
            try
            {
                FolderNameField.SetValue(RenamedFolder, oldFolderName);
                FolderLocField.SetValue(RenamedFolder, oldFolderLoc);
                FolderNameNote = "put back";
                Plugin.Log.LogInfo("[F45] the Vendo's laser folder has its own name again");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] putting the laser folder's name back: " + e.Message); }
            RenamedFolder = null;
        }

        /// <summary>what the Vendo shows for a folder (ItemSpawnerFolderProvider.Directory.Name's rule)</summary>
        internal static string ShownName(ItemSpawnerFolder f)
        {
            if (f == null) return null;
            var loc = f.LocalizedName;
            return string.IsNullOrEmpty(loc.mTerm) ? f.Name : loc.Title();
        }

        /// <summary>the Vendo folders of the game's own rail lasers (resolved again after each initialization)</summary>
        static ExternalReference<ItemSpawnerFolder>[] Folders(out string from)
        {
            foreach (var r in FolderFrom)
            {
                try
                {
                    var item = ExternalReference<ItemDef>.Create(r).GetAsset();
                    if (item == null || !item.TryGetProperty<ItemSpawnerDef>(out var sp)) continue;
                    var fs = sp.Folders?.Where(f => f != null && f.RefId.RefId != null).ToArray();
                    if (fs == null || fs.Length == 0) continue;
                    FolderUsed = string.Join(", ", fs.Select(f => f.RefId.RefId).ToArray());
                    from = "beside " + r.Substring(r.LastIndexOf('/') + 1) + " in " + FolderUsed;
                    return fs.Select(f => ExternalReference<ItemSpawnerFolder>.Create(f.RefId.RefId)).ToArray();
                }
                catch (Exception) { }
            }
            FolderUsed = FallbackFolderRef;
            from = "in " + FallbackFolderRef + " (no laser of the game found)";
            return new[] { ExternalReference<ItemSpawnerFolder>.Create(FallbackFolderRef) };
        }

        static ItemDef MakeDef(LightDef d)
        {
            var def = ScriptableObject.CreateInstance<ItemDef>();
            def.name = "F45_Light_" + d.id;
            def.hideFlags = HideFlags.DontUnloadUnusedAsset;
            def.RefId = ExternalReference.Create(RefOf(d));
            SetField(def, "_prefab", EmptyRef<InternalReference<GameObject>>());
            SetField(def, "_icon", EmptyRef<InternalReference<Texture2D>>());
            SetField(def, "_massGrams", (d.mass > 0f ? d.mass : 0.2f) * 1000f);
            var b = new Bounds();
            if (d.bounds != null && d.bounds.Length == 6) b.SetMinMax(new Vector3(d.bounds[0], d.bounds[1], d.bounds[2]), new Vector3(d.bounds[3], d.bounds[4], d.bounds[5]));
            else b = new Bounds(new Vector3(0f, 0.015f, 0f), new Vector3(0.03f, 0.03f, 0.12f));
            SetField(def, "_bounds", b);
            var sp = def.AddProperty<ItemSpawnerDef>();
            sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
            SetField(sp, "_itemName", d.name);
            SetField(sp, "_itemType", ItemSpawnerDef.ItemType.Attachment);
            SetField(sp, "_folders", new[] { ExternalReference<ItemSpawnerFolder>.Create(FallbackFolderRef) });
            SetField(sp, "_spriteRef", EmptyRef<InternalReference<Sprite>>());
            SetField(sp, "_relatedItems", new ExternalReference<ItemDef>[0]);
            SetField(sp, "_isHidden", false);
            SetField(sp, "_description", "H3VR's " + d.name + ". Added by F45-Redux.");
            return def;
        }

        static T EmptyRef<T>() where T : class => (T)FormatterServices.GetUninitializedObject(typeof(T));

        static void SetField(object o, string name, object value)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, Any);
                if (f != null) { f.SetValue(o, value); return; }
            }
            throw new MissingFieldException(o.GetType().FullName, name);
        }

        // ------------------------------------------------------------------------------------------------ spawning
        static bool BeforeSpawnItemAsync(ItemDef item, Vector3 position, Quaternion rotation, ref Awaitable<GameObject> __result)
        {
            if (item == null || !LightOf.TryGetValue(item, out var d)) return true;
            var src = new AwaitableCompletionSource<GameObject>();
            __result = src.Awaitable;
            Plugin.Instance.StartCoroutine(SpawnRoutine(d, position, rotation, go =>
            {
                try { src.SetResult(go); } catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlight: handing it to the Vendo: " + e.Message); }
            }));
            return false;
        }

        static bool BeforeSpawnItem(ItemDef item, Vector3 position, Quaternion rotation, ref GameObject __result)
        {
            if (item == null || !LightOf.TryGetValue(item, out var d)) return true;
            GameObject made = null;
            var e = SpawnRoutine(d, position, rotation, go => made = go, true);
            while (e.MoveNext()) { }
            __result = made;
            return false;
        }

        internal static IEnumerator SpawnRoutine(LightDef d, Vector3 pos, Quaternion rot, Action<GameObject> done, bool now = false)
        {
            float t0 = Time.realtimeSinceStartup;
            var k = F45LightKit.Ensure(now);
            while (!now && k != null && !k.Ready && !k.Failed && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            GameObject go = null;
            try
            {
                if (k == null || !k.Ready) throw new InvalidOperationException(k == null ? (F45Lights.DocError ?? "no scene") : k.Error ?? "its parts did not load in time");
                var l = k.Build(d, pos, rot, true);
                go = l.gameObject;
                Spawns++;
                LastSpawn = $"{d.name} at {go.transform.position}; parts: {k.Note}; hand pose: {k.PoseState}";
                Plugin.Log.LogInfo("[F45] flashlight spawned: " + LastSpawn);
            }
            catch (Exception e)
            {
                SpawnFailures++;
                LastError = e.Message;
                Plugin.Log.LogError("[F45] the flashlight " + d.name + " could not be spawned: " + e);
            }
            done(go);
        }

        /// <summary>the wrist menu's Clear Everything: the lights no hand holds (directly or on a held gun) go</summary>
        static void AfterClearEverything()
        {
            try
            {
                foreach (var l in F45Lights.Live.ToList())
                {
                    if (l == null) { F45Lights.Live.Remove(l); continue; }
                    if (CompoundBodyUtility.IsPlayerWearingOrHoldingObject(l.gameObject)) continue;
                    UnityEngine.Object.Destroy(l.gameObject);
                    Cleared++;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlights: clearing: " + e.Message); }
        }

        // ------------------------------------------------------------------------------------------------ the icons
        static readonly List<(Image image, Sprite was, string id)> waiting = new List<(Image, Sprite, string)>();
        static bool iconBusy;
        static readonly Queue<LightDef> iconQueue = new Queue<LightDef>();

        static void AfterSetItem(SpawnerItem __instance, ItemSpawnerDef itemSpawnerDef)
        {
            try
            {
                if (itemSpawnerDef == null || !LightOfSpawner.TryGetValue(itemSpawnerDef, out var d)) return;
                if (IconField.GetValue(__instance) is Image img && img != null) Show(img, d);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlight icon: " + e.Message); }
        }

        static void AfterPageSetItem(SpawnerItemPage __instance, ItemDef thisItem)
        {
            try
            {
                if (thisItem == null || !LightOf.TryGetValue(thisItem, out var d)) return;
                if (PageImageField.GetValue(__instance) is Image img && img != null) Show(img, d);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlight icon: " + e.Message); }
        }

        static void Show(Image img, LightDef d)
        {
            if (Icons.TryGetValue(d.id, out var s) && s != null) { img.sprite = s; return; }
            waiting.Add((img, img.sprite, d.id));
            Request(d);
        }

        /// <summary>the icon of d is drawn (once, in turn with the others) when it is not there yet</summary>
        internal static void Request(LightDef d)
        {
            if (Icons.ContainsKey(d.id) || iconQueue.Contains(d)) return;
            iconQueue.Enqueue(d);
            if (!iconBusy && Plugin.Instance != null) Plugin.Instance.StartCoroutine(IconLoop());
        }

        static IEnumerator IconLoop()
        {
            iconBusy = true;
            while (iconQueue.Count > 0)
            {
                var d = iconQueue.Dequeue();
                if (Icons.ContainsKey(d.id)) continue;
                yield return MakeIcon(d);
            }
            iconBusy = false;
        }

        // 4.3 fix: drawn as the game's laser pictures (side view, the studio reflection); a new name, so a picture of the
        // first 4.3 build (three-quarter view, metal without a reflection) is not used again, and is deleted when found
        internal static string IconFile(LightDef d) => "vendo_light_" + SafeId(d) + "_side.png";
        static string OldIconFile(LightDef d) => "vendo_light_" + SafeId(d) + ".png";
        static string SafeId(LightDef d) => System.Text.RegularExpressions.Regex.Replace(d.id, "[^A-Za-z0-9_.-]", "_");
        static string IconPath(LightDef d) => Path.Combine(Plugin.CacheDir, IconFile(d));

        static void LoadIcon(LightDef d)
        {
            try
            {
                try { var old = Path.Combine(Plugin.CacheDir, OldIconFile(d)); if (File.Exists(old)) File.Delete(old); } catch (Exception) { }
                if (!File.Exists(IconPath(d))) { IconStates[d.id] = "not made yet (it is drawn the first time the Vendo shows it)"; return; }
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "F45 " + d.name + " icon" };
                if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(IconPath(d)), true) || tex.width != VendoFlinger.IconW || tex.height != VendoFlinger.IconH)
                {
                    UnityEngine.Object.Destroy(tex);
                    IconStates[d.id] = "the saved icon could not be read; it is drawn again";
                    return;
                }
                SetIcon(d, tex);
                IconStates[d.id] = "loaded from " + IconFile(d);
            }
            catch (Exception e) { IconStates[d.id] = "the saved icon could not be read (" + e.Message + ")"; }
        }

        static void SetIcon(LightDef d, Texture2D tex)
        {
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            var s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            s.name = "F45 " + d.name;
            s.hideFlags = HideFlags.DontUnloadUnusedAsset;
            Icons[d.id] = s;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                var (image, was, id) = waiting[i];
                if (id != d.id) continue;
                if (image != null && image.sprite == was) image.sprite = s;      // not reused for another item meanwhile
                waiting.RemoveAt(i);
            }
        }

        /// <summary>the light drawn as the Vendo draws its items (VendoFlinger.MakeIcon's way: an orthographic 2:1 view of
        /// the item, lit by its own light-probe values, laid on the Vendo's gray ground with a soft shadow)</summary>
        internal static IEnumerator MakeIcon(LightDef d)
        {
            IconStates[d.id] = "being drawn";
            float t0 = Time.realtimeSinceStartup;
            var k = F45LightKit.Ensure(false);
            while (k != null && !k.Ready && !k.Failed && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            GameObject camGo = null, model = null;
            RenderTexture rt = null;
            Cubemap studio = null;
            int layer;
            try
            {
                if (k == null || !k.Ready) throw new InvalidOperationException(k == null ? "no scene" : k.Error ?? "its parts did not load");
                var l = k.Build(d, new Vector3(0f, -6000f, 0f), Quaternion.identity, false);
                model = l.gameObject;
                model.name = "F45 " + d.name + " icon model";
                if (l.RB != null) { l.RB.isKinematic = true; l.RB.detectCollisions = false; }
                l.enabled = false;
                layer = 31;
                for (int i = 31; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) { layer = i; break; }
                foreach (var tr in model.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = layer;
                var sh = new SphericalHarmonicsL2();
                sh.AddAmbientLight(new Color(0.42f, 0.42f, 0.42f));
                sh.AddDirectionalLight(IconKey.normalized, new Color(0.95f, 0.93f, 0.9f), 1.1f);
                var mpb = new MaterialPropertyBlock();
                mpb.CopySHCoefficientArraysFrom(new[] { sh });
                var bounds = new Bounds(); bool anyR = false;
                foreach (var r in model.GetComponentsInChildren<MeshRenderer>(true))
                {
                    r.lightProbeUsage = LightProbeUsage.CustomProvided;
                    r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;      // the studio probe below (metal is dark without one)
                    r.SetPropertyBlock(mpb);
                    if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (!anyR) { bounds = r.bounds; anyR = true; } else bounds.Encapsulate(r.bounds);
                }
                camGo = new GameObject("F45 flashlight icon camera") { layer = layer };
                // 4.3 fix: a reflection for the metal (the lights' Alloy metal maps): the icon is drawn 6 km under the level,
                // far from any probe, where metal reflected nothing and drew nearly black. A small studio: a gray sky
                // brighter above, a darker floor, and a soft highlight from the key light's side, the same in every level
                studio = StudioCube(IconKey.normalized);
                var pgo = new GameObject("F45 flashlight icon reflection") { layer = layer };
                pgo.transform.SetParent(camGo.transform, false);
                pgo.transform.position = bounds.center;
                var probeC = pgo.AddComponent<ReflectionProbe>();
                probeC.mode = ReflectionProbeMode.Custom;
                probeC.customBakedTexture = studio;
                probeC.size = Vector3.one * 4f;
                probeC.importance = 1000;
                probeC.blendDistance = 0f;
                var cam = camGo.AddComponent<Camera>();
                var view = model.transform.rotation * Quaternion.Euler(IconPitch, IconYaw, 0f);
                camGo.transform.rotation = view;
                camGo.transform.position = bounds.center - view * Vector3.forward * 2f;
                float hx = 0f, hy = 0f;
                for (int i = 0; i < 8; i++)
                {
                    var c = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var lp = camGo.transform.InverseTransformPoint(c);
                    hx = Mathf.Max(hx, Mathf.Abs(lp.x)); hy = Mathf.Max(hy, Mathf.Abs(lp.y));
                }
                rt = new RenderTexture(VendoFlinger.IconW, VendoFlinger.IconH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 flashlight icon", antiAliasing = 4 };
                rt.Create();
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                cam.orthographic = true;
                cam.aspect = IconAspect;
                cam.orthographicSize = Mathf.Max(hy, hx / cam.aspect) * 1.12f;
                cam.nearClipPlane = 0.01f; cam.farClipPlane = 5f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.cullingMask = 1 << layer;
                cam.allowHDR = false; cam.allowMSAA = true;
                cam.targetTexture = rt;
                cam.aspect = IconAspect;           // again after the target: kept as set, not the texture's 2:1
                IconEmitterX[d.id] = cam.WorldToViewportPoint(l.Light.transform.position).x;     // the emitter end: left (< 0.5)
                var data = camGo.AddComponent<UniversalAdditionalCameraData>();
                data.renderPostProcessing = false;
                data.renderShadows = false;
                data.antialiasing = AntialiasingMode.None;
            }
            catch (Exception e)
            {
                IconStates[d.id] = "could not be drawn (" + e.Message + ")";
                Plugin.Log.LogWarning($"[F45] {d.name} icon: {IconStates[d.id]}");
                Cleanup(camGo, model, rt);
                if (studio != null) UnityEngine.Object.Destroy(studio);
                Icons[d.id] = null;
                yield break;
            }
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            // framed as the game's items: the drawn outline centered and refit (the first fit is from the box's corners)
            var prev = RenderTexture.active;
            string framing = "first fit";
            Texture2D probe = null;
            try
            {
                var cam = camGo.GetComponent<Camera>();
                RenderTexture.active = rt;
                probe = new Texture2D(VendoFlinger.IconW, VendoFlinger.IconH, TextureFormat.RGBA32, false);
                probe.ReadPixels(new Rect(0, 0, VendoFlinger.IconW, VendoFlinger.IconH), 0, 0, false);
                probe.Apply(false);
                RenderTexture.active = prev;
                if (Outline(probe.GetPixels32(), out var box))
                {
                    float size = cam.orthographicSize, uy = 2f * size / VendoFlinger.IconH, ux = 2f * size * cam.aspect / VendoFlinger.IconW;
                    float cx = (box.xMin + box.xMax) * 0.5f - VendoFlinger.IconW * 0.5f, cy = (box.yMin + box.yMax) * 0.5f - VendoFlinger.IconH * 0.5f;
                    camGo.transform.position += camGo.transform.right * (cx * ux) + camGo.transform.up * (cy * uy);
                    cam.orthographicSize = Mathf.Max(box.height * uy / (2f * IconFill), box.width * ux / (2f * cam.aspect * IconFillWidth));
                    framing = $"outline {box.width} x {box.height} px at first, refit to {IconFill:P0} of the height";
                }
            }
            catch (Exception e) { framing = "refit skipped (" + e.Message + ")"; }
            finally { RenderTexture.active = prev; if (probe != null) UnityEngine.Object.Destroy(probe); }
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            Texture2D shot = null;
            try
            {
                RenderTexture.active = rt;
                shot = new Texture2D(VendoFlinger.IconW, VendoFlinger.IconH, TextureFormat.RGBA32, false);
                shot.ReadPixels(new Rect(0, 0, VendoFlinger.IconW, VendoFlinger.IconH), 0, 0, false);
                shot.Apply(false);
                RenderTexture.active = prev;
                var raw = shot.GetPixels32();
                if (Outline(raw, out var fin)) IconFills[d.id] = new Vector2(fin.width / (float)VendoFlinger.IconW, fin.height / (float)VendoFlinger.IconH);
                var px = VendoFlinger.Compose(raw, out string how);
                how += "; " + framing;
                var tex = new Texture2D(VendoFlinger.IconW, VendoFlinger.IconH, TextureFormat.RGBA32, true) { name = "F45 " + d.name + " icon" };
                tex.SetPixels32(px);
                tex.Apply(true, false);
                try { File.WriteAllBytes(IconPath(d), tex.EncodeToPNG()); IconStates[d.id] = "drawn and kept as " + IconFile(d) + " (" + how + ")"; }
                catch (Exception e) { IconStates[d.id] = "drawn, not kept (" + e.Message + "; " + how + ")"; }
                tex.Apply(true, true);
                SetIcon(d, tex);
                Plugin.Log.LogInfo($"[F45] {d.name} icon: {IconStates[d.id]}");
            }
            catch (Exception e)
            {
                IconStates[d.id] = "could not be drawn (" + e.Message + ")";
                Plugin.Log.LogWarning($"[F45] {d.name} icon: {IconStates[d.id]}");
            }
            finally
            {
                RenderTexture.active = prev;
                if (shot != null) UnityEngine.Object.Destroy(shot);
                Cleanup(camGo, model, rt);
                if (studio != null) UnityEngine.Object.Destroy(studio);
            }
        }

        /// <summary>the icon's reflection: 32 px faces, gray 0.25 below to 0.85 above, and a soft highlight toward key</summary>
        static Cubemap StudioCube(Vector3 key)
        {
            const int N = 32;
            var cube = new Cubemap(N, TextureFormat.RGBA32, false) { name = "F45 icon studio" };
            var px = new Color[N * N];
            for (int f = 0; f < 6; f++)
            {
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float u = (x + 0.5f) / N * 2f - 1f, v = (y + 0.5f) / N * 2f - 1f;
                        Vector3 dir;
                        switch (f)
                        {
                            case 0: dir = new Vector3(1f, -v, -u); break;
                            case 1: dir = new Vector3(-1f, -v, u); break;
                            case 2: dir = new Vector3(u, 1f, v); break;
                            case 3: dir = new Vector3(u, -1f, -v); break;
                            case 4: dir = new Vector3(u, -v, 1f); break;
                            default: dir = new Vector3(-u, -v, -1f); break;
                        }
                        dir.Normalize();
                        float g = 0.25f + 0.6f * Mathf.Clamp01(0.5f + 0.5f * dir.y) + 0.35f * Mathf.Pow(Mathf.Clamp01(Vector3.Dot(dir, key)), 8f);
                        px[y * N + x] = new Color(g, g, g * 0.98f, 1f);
                    }
                cube.SetPixels(px, (CubemapFace)f);
            }
            cube.Apply(false, false);
            return cube;
        }

        /// <summary>the drawn item's box in a picture with a clear background (alpha, or the color where alpha was lost)</summary>
        internal static bool Outline(Color32[] px, out RectInt box)
        {
            int w = VendoFlinger.IconW, h = VendoFlinger.IconH, x0 = w, y0 = h, x1 = -1, y1 = -1;
            int partial = 0;
            for (int i = 0; i < px.Length; i++) if (px[i].a < 250) partial++;
            bool keyed = partial < px.Length / 100;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = px[y * w + x];
                    bool on = keyed ? (c.r | c.g | c.b) > 2 : c.a > 8;
                    if (!on) continue;
                    if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            box = x1 >= x0 ? new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1) : new RectInt();
            return x1 >= x0;
        }

        static void Cleanup(GameObject camGo, GameObject model, RenderTexture rt)
        {
            if (camGo != null) { var c = camGo.GetComponent<Camera>(); if (c != null) c.targetTexture = null; UnityEngine.Object.Destroy(camGo); }
            if (model != null) UnityEngine.Object.Destroy(model);
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        }
    }
}

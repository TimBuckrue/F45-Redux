// F45-Redux 4.2: the Thing Flinger (H3VR's clay thrower, FistVR.ThingFlinger, the same object as the thrower in
// this mod's levels) as an entry of the Vendo in every sandbox level.
//
//   Listing   An ItemDef with an ItemSpawnerDef property ("Thing Flinger", Misc, folder Tools and Toys > Friendly 45 since
//             4.3, Props > Target in 4.2) is added to the
//             content system's tables, as Registration adds the levels' SceneDefs, and the game's ItemDb is rebuilt so
//             the Vendo's folder provider lists it (ItemSpawnerFolderProvider.Initialize reads ItemDb). It has no prefab
//             and no sprite of its own in the content system: the patches below spawn it and show its icon.
//   Spawning  Items.SpawnItemAsync / SpawnItem (what the Vendo's SpawnItem awaits) are answered for this ItemDef only:
//             the thrower is built from the cache by a LevelBuilder, the level's own in this mod's levels, otherwise a
//             "kit" builder in the current scene that loads only what the thrower and its clay pigeons need (3
//             materials, 11 textures, 28 meshes, 8 sounds, 3 effects) and is destroyed with the scene, with everything
//             it made. The thrower is the level's thrower (same BuildSet, same F45Flinger, same panel), loaded with
//             H3VR's small clay pigeon, so START works at once; SCAN OBJECT still takes whatever lies on the tray.
//   Placing   Spawned at a Vendo, it stands on the ground in front of it, facing away from it (the panel toward the
//             player at the Vendo), clear of the Vendo's colliders. Elsewhere, upright where it was asked for.
//   Removing  The wrist menu's Clear Everything (Items.ClearUnequippedItems) removes the Thing Flingers no hand holds,
//             as it removes the game's items. The RecyclR and vault scene saves do not take it: it is not one of the
//             game's items (no SerializableObjectRoot), so a vault scene saved with one loads without it, mod or not.
//   Icon      Drawn once from the thrower itself in the Vendo's style (a 1024 x 512 picture of the item on a gray ground
//             with a soft shadow, drawn for the Vendo's 3:1 display as the game's own) and kept as
//             vendo_thing_flinger_3x1_lit.png in the cache folder.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VendoSpawner = Footlong.VendOS.ItemSpawner.ItemSpawner;
using SpawnerItem = Footlong.VendOS.ItemSpawner.ItemSpawnerItem;
using SpawnerItemPage = Footlong.VendOS.ItemSpawner.ItemItemSpawnerPage;

namespace F45Redux
{
    internal static class VendoFlinger
    {
        internal const string ItemRef = "extref://" + Registration.Module + "/Item/ThingFlinger";
        // 4.3: its own folder "Friendly 45" in the Vendo's Tools and Toys (ToolsAndToys, the folder of Tippy Toy, Gadgets,
        // and Measurement). The game's folders are ItemSpawnerFolder assets with a parent reference and a plain name (no
        // localization term: the Vendo then shows _name as it is), so one more is made at runtime like the ItemDef.
        // Without Tools and Toys it goes where 4.2 put it, Props > Target (or Props).
        internal const string FolderRef = "extref://" + Registration.Module + "/ItemSpawnerFolder/Friendly45";
        internal const string FolderName = "Friendly 45";
        internal const string ToolsRef = "extref://footlong.base/ItemSpawnerFolder/ToolsAndToys";
        internal const string OldFolderRef = "extref://footlong.base/ItemSpawnerFolder/Props/Target";
        internal const string FallbackFolderRef = "extref://footlong.base/ItemSpawnerFolder/Props";
        internal const string ItemName = "Thing Flinger";
        internal const string FlingerId = "ThingFlinger", ClayId = "ClayPigeonSmall";
        // 4.3: the picture is drawn for the Vendo's 3:1 display (see MakeIcon). A new name, so the 4.2 picture (drawn true
        // to 2:1, shown stretched) is never used again; the old file is deleted when found
        // 4.3: drawn in the picture's own light (IconStudio), again under a new name: a picture of an earlier 4.3 build
        // took the level's light and could be black
        internal const string IconFile = "vendo_thing_flinger_3x1_lit.png", OldIconFile = "vendo_thing_flinger.png";
        internal static readonly string[] OldIconFiles = { OldIconFile, "vendo_thing_flinger_3x1.png" };
        internal const int IconW = 1024, IconH = 512;
        // the game's item pictures are 1024 x 512 sprites with the item drawn 1.5 times narrower than it is: the item page
        // shows them at 3:1 (HeaderImageContainer, AspectRatioFitter 3), the list at 114 x 42.75 (2.67:1), both stretched
        // (Image.preserveAspect off). Read from the 5 kg tungsten cube's sprite: its square face is 280 x 425 px.
        internal const float IconShownAspect = 3f;
        internal static ItemSpawnerFolder Folder;

        internal static ItemDef Def;
        internal static ItemSpawnerDef SpawnerDef;
        internal static string FolderUsed;
        internal static Sprite Icon;
        internal static string IconState = "not made yet";
        internal static bool Patched;
        internal static int Registrations, Spawns, SpawnFailures, Cleared;
        internal static string LastError, LastSpawn = "none";
        internal static readonly List<F45Flinger> Live = new List<F45Flinger>();

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        // ------------------------------------------------------------------------------------------------ patches
        /// <summary>from Patches.Apply. Without every patch the entry is not listed (it could not be spawned).</summary>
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
                h.Patch(async, prefix: new HarmonyMethod(typeof(VendoFlinger), nameof(BeforeSpawnItemAsync)));
                h.Patch(sync, prefix: new HarmonyMethod(typeof(VendoFlinger), nameof(BeforeSpawnItem)));
                h.Patch(setItem, postfix: new HarmonyMethod(typeof(VendoFlinger), nameof(AfterSetItem)));
                h.Patch(page, postfix: new HarmonyMethod(typeof(VendoFlinger), nameof(AfterPageSetItem)));
                h.Patch(clear, postfix: new HarmonyMethod(typeof(VendoFlinger), nameof(AfterClearEverything)));
                Patched = true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Plugin.Log.LogWarning("[F45] the Thing Flinger is not in the Vendo: " + e.Message);
            }
        }

        static readonly FieldInfo IconField = AccessTools.Field(typeof(SpawnerItem), "_itemIcon");
        static readonly FieldInfo PageImageField = AccessTools.Field(typeof(SpawnerItemPage), "_image");

        // ------------------------------------------------------------------------------------------------ the listing
        /// <summary>from Registration.Register, after every content initialization</summary>
        internal static void Register(Dictionary<Type, List<ReferencableAsset>> byType, Dictionary<string, ReferencableAsset> byExt)
        {
            if (!Patched) return;
            try
            {
                var data = Plugin.Scene;
                var prop = data?.props?.FirstOrDefault(p => p.id == FlingerId && (p.mask & 1) != 0);
                if (prop == null || data.breakables?.flinger == null)
                {
                    LastError = "the converted levels hold no clay thrower";
                    Plugin.Log.LogWarning("[F45] the Thing Flinger is not in the Vendo: " + LastError);
                    return;
                }
                if (Def == null) Def = MakeDef(data, prop);
                if (!byType.TryGetValue(typeof(ItemDef), out var list)) { list = new List<ReferencableAsset>(); byType.Add(typeof(ItemDef), list); }
                if (!list.Contains(Def)) list.Add(Def);
                byExt[ItemRef] = Def;
                // the folder (Tools and Toys > Friendly 45, else 4.2's Props > Target) is resolved again after each initialization
                string folder;
                var tools = ExternalReference<ItemSpawnerFolder>.Create(ToolsRef).GetAsset();
                if (tools != null)
                {
                    if (Folder == null) Folder = MakeFolder();
                    if (!byType.TryGetValue(typeof(ItemSpawnerFolder), out var flist)) { flist = new List<ReferencableAsset>(); byType.Add(typeof(ItemSpawnerFolder), flist); }
                    if (!flist.Contains(Folder)) flist.Add(Folder);
                    byExt[FolderRef] = Folder;
                    folder = FolderRef;
                }
                else folder = ExternalReference<ItemSpawnerFolder>.Create(OldFolderRef).GetAsset() != null ? OldFolderRef : FallbackFolderRef;
                FolderUsed = folder;
                SetField(SpawnerDef, "_folders", new[] { ExternalReference<ItemSpawnerFolder>.Create(folder) });
                // ItemDb (what the Vendo lists) is built from the content system when it finishes initializing; it is
                // built again when this handler ran after it (the item or the folder missing from it)
                bool rebuilt = false;
                if (!ItemDb.GetAllItems().Contains(Def) || (tools != null && !ItemDb.GetItemSpawnerFolderChildFolders(tools).Contains(Folder)))
                {
                    var regen = typeof(ItemDb).GetMethod("RegenerateDb", Any);
                    if (regen == null) throw new MissingMethodException("ItemDb.RegenerateDb");
                    regen.Invoke(null, null);
                    rebuilt = true;
                }
                if (Icon == null) LoadIcon();
                Registrations++;
                Plugin.Log.LogInfo($"[F45] the Thing Flinger is in the Vendo ({(tools != null ? "Tools and Toys > " + FolderName : folder.Substring(folder.LastIndexOf("ItemSpawnerFolder/", StringComparison.Ordinal) + 18))}){(rebuilt ? "; the item list was rebuilt" : "")}; icon: {IconState}");
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Plugin.Log.LogError("[F45] adding the Thing Flinger to the Vendo failed: " + e);
            }
        }

        /// <summary>4.3: the folder "Friendly 45" under Tools and Toys. Its localized name stays empty (no term), so the
        /// Vendo shows the plain name (ItemSpawnerFolderProvider.Directory.Name). It has no icon: the game's folders have none.</summary>
        static ItemSpawnerFolder MakeFolder()
        {
            var f = ScriptableObject.CreateInstance<ItemSpawnerFolder>();
            f.name = "Friendly45";
            f.hideFlags = HideFlags.DontUnloadUnusedAsset;
            f.RefId = ExternalReference.Create(FolderRef);
            SetField(f, "_parent", ExternalReference<ItemSpawnerFolder>.Create(ToolsRef));
            SetField(f, "_name", FolderName);
            return f;
        }

        static ItemDef MakeDef(SceneData data, PropInfo prop)
        {
            var def = ScriptableObject.CreateInstance<ItemDef>();
            def.name = "Friendly45_ThingFlinger";
            def.hideFlags = HideFlags.DontUnloadUnusedAsset;
            def.RefId = ExternalReference.Create(ItemRef);
            // no prefab and no icon in the content system: empty references, which the game reads as "none"
            SetField(def, "_prefab", EmptyRef<InternalReference<GameObject>>());
            SetField(def, "_icon", EmptyRef<InternalReference<Texture2D>>());
            var body = data.bodies.FirstOrDefault(b => b.path == prop.path);
            SetField(def, "_massGrams", (body != null ? body.mass : 5f) * 1000f);
            SetField(def, "_bounds", ThrowerBounds(data, prop.path));
            var sp = def.AddProperty<ItemSpawnerDef>();
            sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
            SetField(sp, "_itemName", ItemName);
            SetField(sp, "_itemType", ItemSpawnerDef.ItemType.Misc);
            SetField(sp, "_folders", new[] { ExternalReference<ItemSpawnerFolder>.Create(FolderRef) });
            SetField(sp, "_spriteRef", EmptyRef<InternalReference<Sprite>>());
            SetField(sp, "_relatedItems", new ExternalReference<ItemDef>[0]);
            SetField(sp, "_isHidden", false);
            SetField(sp, "_description", "H3VR's clay thrower. Added by F45-Redux.");
            SpawnerDef = sp;
            return def;
        }

        /// <summary>the thrower's size in its own space, from its meshes in the cache (no Unity objects needed)</summary>
        static Bounds ThrowerBounds(SceneData data, string path)
        {
            var mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); var mx = -mn;
            foreach (var r in data.renderers)
            {
                if (r.body_path != path || r.mesh < 0 || r.mesh >= data.meshes.Count || r.space != "body") continue;
                var b = data.meshes[r.mesh].bounds;
                if (b == null || b.Length < 6) continue;
                mn = Vector3.Min(mn, new Vector3(b[0], b[1], b[2])); mx = Vector3.Max(mx, new Vector3(b[3], b[4], b[5]));
            }
            var bounds = new Bounds();
            if (mn.x <= mx.x) bounds.SetMinMax(mn, mx); else bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(0.66f, 1f, 1.2f));
            return bounds;
        }

        /// <summary>an InternalReference with no asset (the game cannot make one at runtime: its constructor throws)</summary>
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
            if (Def == null || item != Def) return true;
            var src = new AwaitableCompletionSource<GameObject>();
            __result = src.Awaitable;
            Plugin.Instance.StartCoroutine(SpawnRoutine(position, rotation, go =>
            {
                try { src.SetResult(go); } catch (Exception e) { Plugin.Log.LogWarning("[F45] Thing Flinger: handing it to the Vendo: " + e.Message); }
            }));
            return false;
        }

        static bool BeforeSpawnItem(ItemDef item, Vector3 position, Quaternion rotation, ref GameObject __result)
        {
            if (Def == null || item != Def) return true;
            GameObject made = null;
            var e = SpawnRoutine(position, rotation, go => made = go, true);
            while (e.MoveNext()) { }
            __result = made;
            return false;
        }

        /// <summary>the builder that makes the thrower: this mod's level when one is up, else the kit in this scene. With
        /// `now`, the kit is loaded at once (Items.SpawnItem is synchronous).</summary>
        static IEnumerator SpawnRoutine(Vector3 pos, Quaternion rot, Action<GameObject> done, bool now = false)
        {
            float t0 = Time.realtimeSinceStartup;
            var cur = LevelBuilder.Current;
            // this mod's level still being built: it makes the thrower when it is done
            while (!now && cur != null && !cur.Built && !cur.Failed && Time.realtimeSinceStartup - t0 < 120f) yield return null;
            LevelBuilder b = cur != null ? (cur.Built ? cur : null) : LevelBuilder.EnsureKit(now);
            while (!now && b != null && b.KitMode && !b.KitReady && !b.KitFailed && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            GameObject go = null;
            try
            {
                if (b == null || (b.KitMode && !b.KitReady)) throw new InvalidOperationException(b == null ? "the level is not ready" : b.KitError ?? "its parts did not load in time");
                var f = b.MakeThingFlinger(pos, rot, true);
                Place(f, pos, rot);
                go = f.gameObject;
                Spawns++;
                LastSpawn = $"at {go.transform.position} facing {go.transform.forward} ({(b.KitMode ? "this level's kit" : "the " + b.Variant + " level")}); {PlaceNote}";
                Plugin.Log.LogInfo("[F45] Thing Flinger spawned " + LastSpawn);
            }
            catch (Exception e)
            {
                SpawnFailures++;
                LastError = e.Message;
                Plugin.Log.LogError("[F45] the Thing Flinger could not be spawned: " + e);
            }
            done(go);
        }

        internal static string PlaceNote = "";
        internal static float PlacedAlong;
        internal static bool PlacedOnGround;
        internal static Footlong.Vendo PlacedVendo;

        /// <summary>at a Vendo: on the ground in front of it, facing away from it, clear of its colliders; elsewhere,
        /// upright at the asked-for spot</summary>
        static void Place(F45Flinger f, Vector3 pos, Quaternion rot)
        {
            var t = f.transform; var rb = f.RB;
            Footlong.Vendo vendo = null; float best = 1.0f;
            foreach (var v in UnityEngine.Object.FindObjectsByType<Footlong.Vendo>(FindObjectsSortMode.None))
            {
                if (v == null || v.SpawnPosition == null) continue;
                float d = Vector3.Distance(v.SpawnPosition.position, pos);
                if (d < best) { best = d; vendo = v; }
            }
            var fwd = (vendo != null ? vendo.transform.forward : rot * Vector3.forward); fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            var up = Quaternion.LookRotation(fwd, Vector3.up);
            if (vendo == null)
            {
                Set(t, rb, pos, up);
                PlaceNote = "no Vendo near: upright where asked";
                return;
            }
            var start = vendo.SpawnPosition.position;
            Set(t, rb, start, up);
            var tb = Bounds(t.gameObject, rb);
            var vb = new Bounds(vendo.transform.position, Vector3.zero); bool any = false;
            // 4.3: the Vendo's spawn shelf slides out while its item spawner is open and in again after. Its colliders
            // count where they are and where they reach when fully out, so the shelf never strikes the thrower
            var shelf = ShelfReach(vendo, out Vector3 reach);
            foreach (var c in vendo.GetComponentsInChildren<Collider>(false))
            {
                if (c == null || c.isTrigger) continue;
                var cb = c.bounds;
                if (shelf != null && c.transform.IsChildOf(shelf)) { var moved = cb; moved.center += reach; cb.Encapsulate(moved); }
                if (!any) { vb = cb; any = true; } else vb.Encapsulate(cb);
            }
            // clear of the Vendo seen from above, with 15 cm to spare
            float along = 0f;
            for (; along < 4f; along += 0.05f)
            {
                var c = tb.center + fwd * along;
                bool apartX = c.x - tb.extents.x > vb.max.x + 0.15f || c.x + tb.extents.x < vb.min.x - 0.15f;
                bool apartZ = c.z - tb.extents.z > vb.max.z + 0.15f || c.z + tb.extents.z < vb.min.z - 0.15f;
                if (!any || apartX || apartZ) break;
            }
            var spot = start + fwd * along;
            pos = start;
            // the ground: the highest solid, still surface under it (not the Vendo, the player, an item, or the thrower)
            float top = Mathf.Max(vendo.transform.position.y, vendo.SpawnPosition.position.y) + 1.5f;
            float ground = vendo.transform.position.y; bool found = false;
            var player = Singleton<Player>.I != null ? Singleton<Player>.I.transform : null;
            foreach (var h in Physics.RaycastAll(new Vector3(spot.x, top, spot.z), Vector3.down, 6f, ~0, QueryTriggerInteraction.Ignore))
            {
                var c = h.collider;
                if (c == null || c.transform.IsChildOf(vendo.transform) || c.transform.IsChildOf(t) || c is CharacterController) continue;
                if (player != null && c.transform.IsChildOf(player)) continue;
                if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;
                if (!found || h.point.y > ground) { ground = h.point.y; found = true; }
            }
            float lift = ground - tb.min.y + 0.01f;
            var final = new Vector3(spot.x, pos.y + lift, spot.z);
            Set(t, rb, final, up);
            PlaceNote = $"in front of the Vendo, {along:F2} m out from its spawn point, {(found ? $"on the ground below ({ground:F2})" : "at the Vendo's foot (no ground found)")}, clear of the {ShelfNote}";
            PlacedAlong = along; PlacedOnGround = found; PlacedVendo = vendo;
        }

        internal static string ShelfNote = "";
        internal static float ShelfReached;

        /// <summary>the Vendo's spawn shelf (its private _spawnShelfTrans) and the world offset from where it is now to
        /// fully out: it moves along its parent's forward by _spawnShelfExtendDistance from _spawnShelfInitialPos. Null
        /// when this game build has no such shelf</summary>
        static Transform ShelfReach(Footlong.Vendo vendo, out Vector3 reach)
        {
            reach = Vector3.zero; ShelfReached = 0f;
            try
            {
                const BindingFlags f = BindingFlags.NonPublic | BindingFlags.Instance;
                var t = typeof(Footlong.Vendo);
                var shelf = t.GetField("_spawnShelfTrans", f)?.GetValue(vendo) as Transform;
                var dist = t.GetField("_spawnShelfExtendDistance", f)?.GetValue(vendo);
                var init = t.GetField("_spawnShelfInitialPos", f)?.GetValue(vendo);
                if (shelf == null || !(dist is float d) || !(init is Vector3 i0)) { ShelfNote = "Vendo (no spawn shelf known)"; return null; }
                var local = i0 + Vector3.forward * d - shelf.localPosition;
                reach = shelf.parent != null ? shelf.parent.TransformVector(local) : local;
                ShelfReached = d;
                ShelfNote = $"spawn shelf fully out ({d:F2} m, {reach.magnitude:F2} m from where it is now)";
                return shelf;
            }
            catch (Exception e)
            {
                ShelfNote = "Vendo (its spawn shelf could not be read: " + e.Message + ")";
                return null;
            }
        }

        static void Set(Transform t, Rigidbody rb, Vector3 p, Quaternion q)
        {
            t.SetPositionAndRotation(p, q);
            if (rb != null) { rb.position = p; rb.rotation = q; rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            Physics.SyncTransforms();
        }

        internal static Bounds Bounds(GameObject go, Rigidbody rb)
        {
            bool any = false; var b = new Bounds(go.transform.position, Vector3.zero);
            foreach (var c in go.GetComponentsInChildren<Collider>(false))
            {
                if (c == null || c.isTrigger || (rb != null && c.attachedRigidbody != rb)) continue;
                if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
            }
            return b;
        }

        /// <summary>the wrist menu's Clear Everything: the Thing Flingers no hand holds go, as the game's items do</summary>
        static void AfterClearEverything()
        {
            try
            {
                foreach (var f in Live.ToList())
                {
                    if (f == null) { Live.Remove(f); continue; }
                    var inter = f.GetComponent<Interactable>();
                    if (inter != null && inter.IsBeingHeld) continue;
                    UnityEngine.Object.Destroy(f.gameObject);
                    Cleared++;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] Thing Flinger: clearing: " + e.Message); }
        }

        // ------------------------------------------------------------------------------------------------ the icon
        static readonly List<(Image image, Sprite was)> waiting = new List<(Image, Sprite)>();
        static bool iconBusy;

        static void AfterSetItem(SpawnerItem __instance, ItemSpawnerDef itemSpawnerDef)
        {
            try
            {
                if (SpawnerDef == null || itemSpawnerDef != SpawnerDef) return;
                if (IconField.GetValue(__instance) is Image img && img != null) Show(img);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] Thing Flinger icon: " + e.Message); }
        }

        static void AfterPageSetItem(SpawnerItemPage __instance, ItemDef thisItem)
        {
            try
            {
                if (Def == null || thisItem != Def) return;
                if (PageImageField.GetValue(__instance) is Image img && img != null) Show(img);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] Thing Flinger icon: " + e.Message); }
        }

        static void Show(Image img)
        {
            if (Icon != null) { img.sprite = Icon; return; }
            waiting.Add((img, img.sprite));
            if (!iconBusy && Plugin.Instance != null) Plugin.Instance.StartCoroutine(MakeIcon());
        }

        static string IconPath => Path.Combine(Plugin.CacheDir, IconFile);

        static void LoadIcon()
        {
            try
            {
                // 4.3: 4.2's picture (true to 2:1, shown stretched to 3:1 by the Vendo) is not used again
                foreach (var name in OldIconFiles)
                    try { var old = Path.Combine(Plugin.CacheDir, name); if (File.Exists(old)) File.Delete(old); } catch (Exception) { }
                if (!File.Exists(IconPath)) { IconState = "not made yet (it is drawn the first time the Vendo shows it)"; return; }
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "F45 Thing Flinger icon" };
                if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(IconPath), true) || tex.width != IconW || tex.height != IconH)
                {
                    UnityEngine.Object.Destroy(tex);
                    IconState = "the saved icon could not be read; it is drawn again";
                    return;
                }
                SetIcon(tex);
                IconState = "loaded from " + IconFile;
            }
            catch (Exception e) { IconState = "the saved icon could not be read (" + e.Message + ")"; }
        }

        static void SetIcon(Texture2D tex)
        {
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            Icon = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            Icon.name = "F45 Thing Flinger";
            Icon.hideFlags = HideFlags.DontUnloadUnusedAsset;
            foreach (var (image, was) in waiting)
                if (image != null && image.sprite == was) image.sprite = Icon;      // not reused for another item meanwhile
            waiting.Clear();
        }

        internal const float IconYaw = 145f, IconPitch = 12f;
        internal static readonly Vector3 IconKey = new Vector3(-0.35f, 0.85f, -0.4f);       // where the key light stands
        internal const float IconFill = 0.83f, IconFillWidth = 0.92f;
        internal static string IconFraming = "";

        /// <summary>the drawn item's outline in a rendered picture (the same alpha rule as Compose), in pixels</summary>
        internal static bool Outline(Color32[] src, out RectInt box)
        {
            int n = IconW * IconH, partial = 0;
            for (int i = 0; i < n; i++) if (src[i].a < 250) partial++;
            bool keyed = partial < n / 100;
            int x0 = IconW, y0 = IconH, x1 = -1, y1 = -1;
            for (int y = 0; y < IconH; y++)
                for (int x = 0; x < IconW; x++)
                {
                    var c = src[y * IconW + x];
                    bool on = keyed ? (c.r | c.g | c.b) > 2 : c.a > 127;
                    if (!on) continue;
                    if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            box = x1 >= x0 ? new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1) : new RectInt();
            return x1 >= x0;
        }

        /// <summary>the thrower drawn as the Vendo draws its items: an orthographic 3:1 view on a 1024 x 512 picture, lit the same
        /// way in every level (the picture's own lights, IconStudio), then laid on a gray, slightly grainy
        /// ground with a soft shadow below and to the right, as the game's own item pictures have them</summary>
        internal static IEnumerator MakeIcon()
        {
            if (iconBusy || Icon != null) yield break;
            iconBusy = true;
            IconState = "being drawn";
            float t0 = Time.realtimeSinceStartup;
            var cur = LevelBuilder.Current;
            while (cur != null && !cur.Built && !cur.Failed && Time.realtimeSinceStartup - t0 < 120f) yield return null;
            LevelBuilder b = cur != null ? (cur.Built ? cur : null) : LevelBuilder.EnsureKit(false);
            while (b != null && b.KitMode && !b.KitReady && !b.KitFailed && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            GameObject camGo = null, model = null;
            RenderTexture rt = null;
            Camera cam = null;
            IconStudio studio = null;
            int layer = -1;
            try
            {
                if (b == null || (b.KitMode && !b.KitReady)) throw new InvalidOperationException(b == null ? "no level" : b.KitError ?? "its parts did not load");
                var f = b.MakeThingFlinger(new Vector3(0f, -6000f, 0f), Quaternion.identity, false);
                model = f.gameObject;
                model.name = "F45 Thing Flinger icon model";
                if (f.RB != null) { f.RB.isKinematic = true; f.RB.detectCollisions = false; }
                f.MuzzleElevation = f.Elevation;
                if (f.Barrel != null) f.Barrel.localRotation = Quaternion.Euler(-f.MuzzleElevation, 0f, 0f);
                f.enabled = false;
                layer = FreeLayer();
                foreach (var tr in model.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = layer;
                var rs = model.GetComponentsInChildren<MeshRenderer>(true);
                var bounds = new Bounds(); bool anyR = false;
                foreach (var r in rs)
                {
                    IconStudio.Prepare(r);
                    if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (!anyR) { bounds = r.bounds; anyR = true; } else bounds.Encapsulate(r.bounds);
                }
                if (f.Canvas != null)
                {
                    var wc = new Vector3[4]; ((RectTransform)f.Canvas.transform).GetWorldCorners(wc);
                    foreach (var w in wc) bounds.Encapsulate(w);
                }
                camGo = new GameObject("F45 Thing Flinger icon camera");
                camGo.layer = layer;
                studio = new IconStudio(camGo.transform, model.transform.rotation * IconKey, false, layer);
                cam = camGo.AddComponent<Camera>();
                var view = model.transform.rotation * Quaternion.Euler(IconPitch, IconYaw, 0f);
                camGo.transform.rotation = view;
                camGo.transform.position = bounds.center - view * Vector3.forward * 10f;
                // fit: the item's corners in the camera's space
                float hx = 0f, hy = 0f;
                for (int i = 0; i < 8; i++)
                {
                    var c = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var l = camGo.transform.InverseTransformPoint(c);
                    hx = Mathf.Max(hx, Mathf.Abs(l.x)); hy = Mathf.Max(hy, Mathf.Abs(l.y));
                }
                rt = IconStudio.Target("F45 Thing Flinger icon");
                // 4.3: a 3:1 view squeezed into the 1024 x 512 picture, as the game's own pictures are drawn: the Vendo
                // shows them at 3:1 on the item page (and 2.67:1 in the list), so the item looks true there. 4.2 drew a
                // true 2:1 view, which the Vendo then stretched 1.5 times wide ("squished")
                IconStudio.Setup(cam, rt, IconShownAspect, layer);
                cam.orthographicSize = Mathf.Max(hy, hx / cam.aspect) * 1.12f;
                cam.nearClipPlane = 0.1f; cam.farClipPlane = 30f;
            }
            catch (Exception e)
            {
                IconState = "could not be drawn (" + e.Message + ")";
                Plugin.Log.LogWarning("[F45] Thing Flinger icon: " + IconState);
                Cleanup(camGo, model, rt);
                studio?.Dispose();
                iconBusy = false;
                yield break;
            }
            yield return null;
            // 4.3: framed as the game's items: the drawn outline centered, 83 % of the picture's height (the 5 kg cube's
            // sprite: 425 of 512 px), and at most 92 % of its width. The fit above is from the bounding box's corners,
            // which stand well outside the thrower's outline seen at this angle
            try
            {
                if (Outline(studio.Shoot(cam, rt), out var box))
                {
                    float size = cam.orthographicSize, uy = 2f * size / IconH, ux = 2f * size * cam.aspect / IconW;
                    float cx = (box.xMin + box.xMax) * 0.5f - IconW * 0.5f, cy = (box.yMin + box.yMax) * 0.5f - IconH * 0.5f;
                    camGo.transform.position += camGo.transform.right * (cx * ux) + camGo.transform.up * (cy * uy);
                    cam.orthographicSize = Mathf.Max(box.height * uy / (2f * IconFill), box.width * ux / (2f * cam.aspect * IconFillWidth));
                    IconFraming = $"outline {box.width} x {box.height} px at first, refit to {IconFill:P0} of the height";
                }
                else IconFraming = "no outline found: the first fit kept";
            }
            catch (Exception e) { IconFraming = "refit skipped (" + e.Message + ")"; }
            yield return null;
            try
            {
                var px = Compose(studio.Shoot(cam, rt), out string how);
                var tex = new Texture2D(IconW, IconH, TextureFormat.RGBA32, true) { name = "F45 Thing Flinger icon" };
                tex.SetPixels32(px);
                tex.Apply(true, false);
                how += "; " + IconFraming + "; " + IconStudio.LastLighting;
                try { File.WriteAllBytes(IconPath, tex.EncodeToPNG()); IconState = "drawn and kept as " + IconFile + " (" + how + ")"; }
                catch (Exception e) { IconState = "drawn, not kept (" + e.Message + "; " + how + ")"; }
                tex.Apply(true, true);
                SetIcon(tex);
                Plugin.Log.LogInfo("[F45] Thing Flinger icon: " + IconState);
            }
            catch (Exception e)
            {
                IconState = "could not be drawn (" + e.Message + ")";
                Plugin.Log.LogWarning("[F45] Thing Flinger icon: " + IconState);
            }
            finally
            {
                Cleanup(camGo, model, rt);
                studio?.Dispose();
                iconBusy = false;
            }
        }

        static void Cleanup(GameObject camGo, GameObject model, RenderTexture rt)
        {
            if (camGo != null) { var c = camGo.GetComponent<Camera>(); if (c != null) c.targetTexture = null; UnityEngine.Object.Destroy(camGo); }
            if (model != null) UnityEngine.Object.Destroy(model);
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        }

        /// <summary>a layer no one named (the model and its camera only), the highest first</summary>
        static int FreeLayer()
        {
            for (int l = 31; l >= 8; l--) if (string.IsNullOrEmpty(LayerMask.LayerToName(l))) return l;
            return 31;
        }

        /// <summary>the drawn item on the Vendo's ground: gray (134, 134, 132) with a fine grain, a soft shadow 14 px
        /// down and right, the item over it (its edges as the multisampling left them)</summary>
        internal static Color32[] Compose(Color32[] src, out string how)
        {
            int n = IconW * IconH;
            var a = new float[n];
            int partial = 0;
            for (int i = 0; i < n; i++) { a[i] = src[i].a / 255f; if (src[i].a < 250) partial++; }
            bool keyed = partial < n / 100;      // the pipeline kept no alpha: the item is what is not the clear color
            if (keyed)
                for (int i = 0; i < n; i++) a[i] = (src[i].r | src[i].g | src[i].b) > 2 ? 1f : 0f;
            how = keyed ? "outline from the color" : "outline from the alpha";
            // the shadow: the outline moved down and to the right, blurred three times (close to a Gaussian)
            // (4.3: across, offset and blur are 1.5 times smaller, since the Vendo shows the picture 1.5 times wider)
            const int dx = 9, dy = -14, rad = 9, radX = 6;
            var sh = new float[n];
            for (int y = 0; y < IconH; y++)
                for (int x = 0; x < IconW; x++)
                {
                    int sx = x - dx, sy = y - dy;
                    sh[y * IconW + x] = sx >= 0 && sy >= 0 && sx < IconW && sy < IconH ? a[sy * IconW + sx] : 0f;
                }
            var tmp = new float[n];
            for (int pass = 0; pass < 3; pass++) { BoxBlur(sh, tmp, IconW, IconH, radX, true); BoxBlur(tmp, sh, IconW, IconH, rad, false); }
            var outp = new Color32[n];
            uint seed = 2166136261;
            for (int y = 0; y < IconH; y++)
                for (int x = 0; x < IconW; x++)
                {
                    int i = y * IconW + x;
                    // grain: coarse (4 px cells) and fine, a few levels either way, as the game's concrete-gray ground
                    // (4.3: the cells 1.5 times narrower across, square as shown)
                    float g = (Hash((uint)((x * 3 / 2) >> 2), (uint)(y >> 2), seed) - 0.5f) * 6f + (Hash((uint)(x * 3 / 2), (uint)y, seed ^ 0x9E3779B9u) - 0.5f) * 3f;
                    float dark = 1f - 0.38f * Mathf.Clamp01(sh[i]);
                    float br = (134f + g) * dark, bg = (134f + g) * dark, bb = (132f + g) * dark;
                    float ai = keyed ? a[i] : 1f;
                    float r, gg, bl;
                    if (keyed) { r = src[i].r * ai + br * (1f - ai); gg = src[i].g * ai + bg * (1f - ai); bl = src[i].b * ai + bb * (1f - ai); }
                    else { r = src[i].r + br * (1f - a[i]); gg = src[i].g + bg * (1f - a[i]); bl = src[i].b + bb * (1f - a[i]); }
                    outp[i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(gg), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(bl), 0, 255), 255);
                }
            return outp;
        }

        static float Hash(uint x, uint y, uint s)
        {
            uint h = s ^ (x * 0x8DA6B343u) ^ (y * 0xD8163841u);
            h ^= h >> 13; h *= 0x5BD1E995u; h ^= h >> 15;
            return (h & 0xFFFF) / 65535f;
        }

        static void BoxBlur(float[] from, float[] to, int w, int h, int r, bool horizontal)
        {
            float inv = 1f / (2 * r + 1);
            if (horizontal)
                for (int y = 0; y < h; y++)
                {
                    float acc = 0f; int row = y * w;
                    for (int k = -r; k <= r; k++) acc += from[row + Mathf.Clamp(k, 0, w - 1)];
                    for (int x = 0; x < w; x++)
                    {
                        to[row + x] = acc * inv;
                        acc += from[row + Mathf.Min(x + r + 1, w - 1)] - from[row + Mathf.Max(x - r, 0)];
                    }
                }
            else
                for (int x = 0; x < w; x++)
                {
                    float acc = 0f;
                    for (int k = -r; k <= r; k++) acc += from[Mathf.Clamp(k, 0, h - 1) * w + x];
                    for (int y = 0; y < h; y++)
                    {
                        to[y * w + x] = acc * inv;
                        acc += from[Mathf.Min(y + r + 1, h - 1) * w + x] - from[Mathf.Max(y - r, 0) * w + x];
                    }
                }
        }
    }

    public partial class LevelBuilder
    {
        /// <summary>4.2: the Thing Flinger's kit in one of the game's own sandbox levels (none in this mod's levels)</summary>
        internal static LevelBuilder Kit;
        /// <summary>this mod's level when one is up, else the kit: where the props' shared rules (shards, blasts, distance
        /// grabs) find their builder</summary>
        internal static LevelBuilder Active => Current != null ? Current : Kit;
        internal bool KitMode, KitReady, KitFailed;
        internal string KitError, KitNote = "";
        internal double KitSeconds;
        readonly Dictionary<int, byte[]> meshBlobs = new Dictionary<int, byte[]>();
        Transform vendoRoot;

        internal Transform VendoRoot
        {
            get
            {
                if (vendoRoot == null) { vendoRoot = new GameObject("From the Vendo").transform; vendoRoot.SetParent(transform, false); }
                return vendoRoot;
            }
        }

        /// <summary>a kit mesh's bytes (positions first), for the grips' measurements; null when it was not read</summary>
        internal byte[] MeshBlob(int id) => meshBlobs.TryGetValue(id, out var b) ? b : null;

        /// <summary>the kit of the current scene, made (and its parts loaded over the next frames, or at once) when needed</summary>
        internal static LevelBuilder EnsureKit(bool now)
        {
            var scene = SceneManager.GetActiveScene();
            if (Kit != null && Kit.gameObject.scene == scene) return Kit;
            if (Kit != null) { Destroy(Kit.gameObject); Kit = null; }
            if (!scene.IsValid()) return null;
            var go = new GameObject("F45Redux (Thing Flinger)");
            SceneManager.MoveGameObjectToScene(go, scene);
            var b = go.AddComponent<LevelBuilder>();
            b.KitMode = true; b.Variant = "kit"; b.Mask = 1;
            b.Stats.Variant = "kit";
            Kit = b;
            if (now) { var e = b.KitLoad(true); while (e.MoveNext()) { } }
            else b.StartCoroutine(b.KitLoad(false));
            return b;
        }

        /// <summary>what the thrower and its clay pigeons are made of, by cache id</summary>
        internal sealed class KitParts
        {
            internal PropInfo Flinger, Clay;
            internal readonly HashSet<string> Bodies = new HashSet<string>();
            internal readonly HashSet<int> RendererMeshes = new HashSet<int>(), ColliderMeshes = new HashSet<int>(), FxMeshes = new HashSet<int>();
            internal readonly HashSet<int> Materials = new HashSet<int>(), Textures = new HashSet<int>(), Clips = new HashSet<int>();
        }

        internal static KitParts PartsFor(SceneData d, int mask)
        {
            var k = new KitParts
            {
                Flinger = d.props?.FirstOrDefault(p => p.id == VendoFlinger.FlingerId && (p.mask & mask) != 0),
                Clay = d.props?.FirstOrDefault(p => p.id == VendoFlinger.ClayId && (p.mask & mask) != 0),
            };
            foreach (var root in new[] { k.Flinger?.path, k.Clay?.path })
            {
                if (root == null) continue;
                foreach (var b in d.bodies)
                    if ((b.mask & mask) != 0 && b.path != null && (b.path == root || b.path.StartsWith(root + "/", StringComparison.Ordinal))) k.Bodies.Add(b.path);
            }
            foreach (var r in d.renderers)
            {
                if ((r.mask & mask) == 0 || r.body_path == null || !k.Bodies.Contains(r.body_path)) continue;
                if (r.mesh >= 0) k.RendererMeshes.Add(r.mesh);
                if (r.mats != null) foreach (var m in r.mats) if (m >= 0) k.Materials.Add(m);
            }
            foreach (var c in d.colliders)
                if ((c.mask & mask) != 0 && c.body_path != null && k.Bodies.Contains(c.body_path) && c.type == "mesh" && c.mesh >= 0) k.ColliderMeshes.Add(c.mesh);
            var bk = d.breakables;
            var fxIds = new HashSet<int>();
            foreach (var s in bk?.shatter ?? new List<ShatterInfo>())
            {
                if (s.body == null || !k.Bodies.Contains(s.body)) continue;
                foreach (var sp in s.spawn ?? new List<SpawnInfo>()) fxIds.Add(sp.fx);
                if (s.audio?.clips != null) foreach (var c in s.audio.clips) k.Clips.Add(c);
            }
            foreach (var fx in bk?.fx ?? new List<FxInfo>())
            {
                if (!fxIds.Contains(fx.id)) continue;
                foreach (var sy in fx.systems ?? new List<FxSystem>())
                {
                    var r = sy.renderer;
                    if (r == null) continue;
                    if (r.material >= 0) k.Materials.Add(r.material);
                    if (r.texture >= 0) k.Textures.Add(r.texture);
                    if (r.meshes != null) foreach (var m in r.meshes) if (m >= 0) k.FxMeshes.Add(m);
                }
                if (fx.audio != null && fx.audio.clip >= 0) k.Clips.Add(fx.audio.clip);
            }
            var fl = bk?.flinger;
            if (fl != null)
            {
                if (fl.fire?.clips != null) foreach (var c in fl.fire.clips) k.Clips.Add(c);
                if (fl.beeps != null) foreach (var be in fl.beeps) if (be?.clips != null) foreach (var c in be.clips) k.Clips.Add(c);
                if (fl.sprites != null) foreach (var s in fl.sprites) if (s.texture >= 0) k.Textures.Add(s.texture);
            }
            foreach (var m in d.materials)
            {
                if (!k.Materials.Contains(m.id)) continue;
                foreach (var t in new[] { m.@base, m.normal, m.pbr, m.emissionMap, m.detail }) if (t >= 0) k.Textures.Add(t);
            }
            return k;
        }

        /// <summary>meshes of the cache read one by one from meshes.bin (the level's whole-file buffer is gone after its
        /// build, and the kit never reads the whole file); renderers' meshes are not readable on the CPU, colliders' are,
        /// as the level makes them</summary>
        void EnsureMeshes(SceneData d, IEnumerable<int> ids, bool readable, Dictionary<int, Mesh> into = null)
        {
            if (meshes == null) meshes = new Mesh[d.meshes.Count];
            FileStream fs = null;
            try
            {
                foreach (var id in ids)
                {
                    if (id < 0 || id >= d.meshes.Count) continue;
                    if (into == null ? meshes[id] != null : into.ContainsKey(id)) continue;
                    var mi = d.meshes[id];
                    if (!meshBlobs.TryGetValue(id, out var blob))
                    {
                        if (fs == null) fs = new FileStream(Path.Combine(Plugin.CacheDir, "meshes.bin"), FileMode.Open, FileAccess.Read, FileShare.Read);
                        blob = new byte[mi.len];
                        fs.Seek(mi.off, SeekOrigin.Begin);
                        int got = 0;
                        while (got < blob.Length) { int k = fs.Read(blob, got, blob.Length - got); if (k <= 0) throw new EndOfStreamException("meshes.bin ends inside mesh " + id); got += k; }
                        meshBlobs[id] = blob;
                    }
                    var local = new MeshInfo { id = mi.id, name = mi.name, sha1 = mi.sha1, off = 0, len = mi.len, v = mi.v, i = mi.i, flags = mi.flags, sub = mi.sub, bounds = mi.bounds, collision = mi.collision };
                    var mesh = Track(Assets.Mesh(blob, local, readable));
                    if (into != null) into[id] = mesh; else meshes[id] = mesh;
                }
            }
            finally { fs?.Dispose(); }
        }

        /// <summary>the kit: only what the thrower, its panel, and its clay pigeons need, from the cache. The files are read
        /// on a worker thread; the textures, materials, meshes, sounds, and effects are made on the main thread.</summary>
        IEnumerator KitLoad(bool now)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var data = Plugin.Scene;
            root = transform;
            bodyRoot = new GameObject("Targets").transform; bodyRoot.SetParent(root, false);
            var head = Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
            HeadCamera = head != null ? head.GetComponent<Camera>() : Camera.main;
            KitParts k = null;
            Task<Dictionary<string, byte[]>> read = null;
            try
            {
                if (Materials.FootlongStandard() == null) throw new InvalidOperationException("the game's shader '" + Materials.ShaderName + "' is not loaded");
                k = PartsFor(data, Mask);
                if (k.Flinger == null) throw new InvalidOperationException("the converted levels hold no clay thrower");
                var names = new List<string>();
                foreach (var t in data.textures) if (k.Textures.Contains(t.id)) names.Add(t.file);
                foreach (var s in data.breakables?.sfx ?? new List<SfxInfo>()) if (k.Clips.Contains(s.id) && !string.IsNullOrEmpty(s.file)) names.Add(s.file);
                var dir = Plugin.CacheDir;
                Func<Dictionary<string, byte[]>> readAll = () =>
                {
                    var dd = new Dictionary<string, byte[]>();
                    foreach (var n in names) if (!dd.ContainsKey(n)) dd[n] = File.ReadAllBytes(Path.Combine(dir, n));
                    return dd;
                };
                read = now ? Task.FromResult(readAll()) : Task.Run(readAll);
            }
            catch (Exception e) { KitFail(e); yield break; }
            while (!read.IsCompleted) yield return null;
            Dictionary<string, byte[]> files;
            try
            {
                if (read.IsFaulted) throw read.Exception.GetBaseException();
                files = read.Result;
                BasicTextures(data);
            }
            catch (Exception e) { KitFail(e); yield break; }
            slice = System.Diagnostics.Stopwatch.StartNew();
            foreach (var t in data.textures)
            {
                if (!k.Textures.Contains(t.id)) continue;
                try { textures[t.id] = Track(Assets.Texture(files[t.file], "F45 " + t.name, t.id < WorldTextures.Length && WorldTextures[t.id])); }
                catch (Exception e) { Plugin.Log.LogWarning($"[F45] Thing Flinger: texture {t.name}: {e.Message}"); }
                if (!now && slice.ElapsedMilliseconds > 8) { yield return null; slice.Restart(); }
            }
            try
            {
                materials = new Material[data.materials.Count];
                foreach (var m in data.materials) if (k.Materials.Contains(m.id)) materials[m.id] = Track(Materials.Make(m, textures, white, flatNormal));
                EnsureMeshes(data, k.RendererMeshes, false);
                EnsureMeshes(data, k.ColliderMeshes, true);
                var fxMeshes = new Dictionary<int, Mesh>();
                EnsureMeshes(data, k.FxMeshes, true, fxMeshes);
                IndexBodyParts(data);
                // the effects and sounds (shared statics: no level of this mod is up, see SpawnRoutine)
                F45Fx.Reset();
                F45Fx.LevelMaterials = materials;
                F45Fx.Textures = textures;
                F45Fx.Track = o => Track(o);
                var fxRoot = new GameObject("Effects");
                fxRoot.transform.SetParent(root, false);
                F45Fx.Root = fxRoot.transform;
                F45Fx.MeshOf = id => fxMeshes.TryGetValue(id, out var m) ? m : null;
                F45Sfx.Load(data.breakables, files, o => Track(o));
                if (k.Clay != null) F45Grips.Setup(this, data, null, new[] { k.Clay.id });
                Built = true;
                KitReady = true;
                KitSeconds = sw.Elapsed.TotalSeconds;
                KitNote = $"{k.Textures.Count} textures, {k.Materials.Count} materials, {k.RendererMeshes.Count + k.ColliderMeshes.Count + k.FxMeshes.Count} meshes, {k.Clips.Count} sounds in {KitSeconds:F2} s";
                Plugin.Log.LogInfo("[F45] Thing Flinger: parts loaded for this level: " + KitNote);
            }
            catch (Exception e) { KitFail(e); }
        }

        void KitFail(Exception e)
        {
            KitFailed = true;
            KitError = e.Message;
            Plugin.Log.LogError("[F45] Thing Flinger: its parts could not be loaded: " + e);
        }

        /// <summary>a Thing Flinger as the level's own (BuildSet, F45Flinger, panel), loaded with H3VR's small clay pigeon,
        /// not switched on. live: one the player has (removed with Clear Everything), not the icon's model.</summary>
        internal F45Flinger MakeThingFlinger(Vector3 pos, Quaternion rot, bool live)
        {
            var data = Plugin.Scene;
            var info = data.breakables?.flinger;
            var k = PartsFor(data, Mask);
            if (info == null || k.Flinger == null) throw new InvalidOperationException("the converted levels hold no clay thrower");
            if (!KitMode)
            {
                // in this mod's level: its own textures and materials; meshes and the body index only if its props were not built
                if (rendByBody.Count == 0 && collByBody.Count == 0) IndexBodyParts(data);
                EnsureMeshes(data, k.RendererMeshes, false);
                EnsureMeshes(data, k.ColliderMeshes, true);
            }
            var s = SpawnPropSet(k.Flinger.path, pos, rot, VendoRoot, false, null);
            if (s == null || !s.Transforms.TryGetValue(k.Flinger.path, out var body)) throw new InvalidOperationException("the thrower's body was not built");
            body.name = VendoFlinger.ItemName;
            s.Bodies.TryGetValue(k.Flinger.path, out var rb);
            var f = AttachFlinger(body, rb, k.Flinger.path, s.Nodes, info, true, out _);
            var flags = k.Flinger.flags != null ? new Dictionary<string, string>(k.Flinger.flags) : new Dictionary<string, string>();
            flags.Remove("m_isSwitchedOn");      // H3VR's vault switched the level's thrower on; this one waits for START
            f.ConfigureFromFlags(flags);
            if (k.Clay != null)
            {
                f.ScannedPath = k.Clay.path; f.ScannedItem = null;
                f.ScannedName = string.IsNullOrEmpty(k.Clay.displayName) ? k.Clay.id : k.Clay.displayName;
                f.HasScanned = true;
                f.UpdateButtonDisplay();
            }
            if (live) VendoFlinger.Live.Add(f);
            return f;
        }
    }
}

// 4.2 self-test of the Thing Flinger in the Vendo (src/VendoFlinger.cs), started with `-f45-autotest flinger`: in the
// Hub, the entry in the content system and in the item list the Vendo shows (built by the Vendo's own folder provider);
// then in the game's own Indoor Range (a sandbox level this mod builds nothing in), its icon, a thrower spawned through
// the Vendo's own ItemSpawner.SpawnItem, where it stands, its panel, a clay pigeon thrown by START NOW (it exists, it
// flies, and a .45 through the hit relay breaks it), the wrist menu's Clear Everything, and, after the return to the Hub,
// that nothing of it is left. Waits are in game time with real-time limits, as in the other stages.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Footlong;
using Footlong.Content;
using UnityEngine;
using VendoSpawner = Footlong.VendOS.ItemSpawner.ItemSpawner;
using FolderProvider = Footlong.VendOS.ItemSpawner.ItemSpawnerFolderProvider;

namespace F45Redux
{
    public partial class Autotest
    {
        IEnumerator VendoFlingerRun(List<SceneDef> all)
        {
            Stage("the Thing Flinger in the Vendo's list", 60f);
            var def = VendoFlinger.Def; var sp = VendoFlinger.SpawnerDef;
            Check("Thing Flinger registered as an item", def != null && sp != null && ContentLoadManager.GetAssetsOfType<ItemDef>().Contains(def) && ExternalReference<ItemDef>.Create(VendoFlinger.ItemRef).GetAsset() == def,
                  def == null ? "no item (" + (VendoFlinger.LastError ?? (VendoFlinger.Patched ? "not registered" : "not patched")) + ")" : $"{def.RefId}, {VendoFlinger.Registrations} registration(s), mass {def.MassGrams / 1000f:F1} kg, bounds {def.Bounds.size}");
            if (def == null || sp == null) { Summary(); finished = true; yield break; }
            var folder = ExternalReference<ItemSpawnerFolder>.Create(VendoFlinger.FolderUsed ?? VendoFlinger.FolderRef).GetAsset();
            bool inDb = folder != null && ItemDb.GetItemSpawnerFolderChildItems(folder).Contains(sp);
            // the list as the Vendo builds it: its own folder provider over ItemDb (ItemSpawner.Opened)
            var prov = new FolderProvider();
            var init = prov.Initialize();
            float ti = Time.realtimeSinceStartup;
            while (!init.IsCompleted && Time.realtimeSinceStartup - ti < 30f) yield return null;
            var dir = init.IsCompleted ? prov.GetDirectoryForItem(sp) : null;
            bool listed = dir != null && dir.ChildItems.Contains(sp);
            var path = new List<string>();
            for (var d = dir; d != null; d = d.Parent) path.Insert(0, d.Name);
            // 4.3: in Tools and Toys, in a folder of its own named "Friendly 45" (the name the Vendo shows: the folder has no
            // localization term), listed after the game's own sub-folders there
            var parentDir = dir?.Parent;
            var siblings = parentDir != null ? parentDir.ChildDirectories.Select(x => x.Name).ToList() : new List<string>();
            bool place = path.Count >= 2 && path[path.Count - 1] == VendoFlinger.FolderName && path[path.Count - 2] == "Tools and Toys" && VendoFlinger.FolderUsed == VendoFlinger.FolderRef
                         && folder == VendoFlinger.Folder && folder.Parent == ExternalReference<ItemSpawnerFolder>.Create(VendoFlinger.ToolsRef).GetAsset();
            Check("the Vendo's list holds \"Thing Flinger\" in Tools and Toys > Friendly 45", place && inDb && listed && sp.ItemName == "Thing Flinger" && !sp.IsHidden && sp.Type == ItemSpawnerDef.ItemType.Misc,
                  $"folder {VendoFlinger.FolderUsed} ('{(folder != null ? folder.Name : "missing")}'), in ItemDb {inDb}; the Vendo's folder provider lists it under {string.Join(" > ", path.ToArray())} ({(dir != null ? dir.ChildItems.Count + " items there" : "not found")}); " +
                  $"the folders there, in the Vendo's order: {string.Join(", ", siblings.ToArray())}; name '{sp.ItemName}', type {sp.Type}, hidden {sp.IsHidden}");
            // the game's own item pictures in the same list (Tools and Toys and its folders), for the icon check below
            var gameAspects = new List<string>(); var aspects = new List<float>();
            if (parentDir != null)
            {
                var stack = new Stack<Footlong.VendOS.ItemSpawner.IItemSpawnerDirectory>(); stack.Push(parentDir);
                while (stack.Count > 0 && aspects.Count < 8)
                {
                    var d = stack.Pop();
                    foreach (var c in d.ChildDirectories) stack.Push(c);
                    foreach (var it in d.ChildItems)
                    {
                        if (aspects.Count >= 8 || it == sp || it.Sprite == null) continue;
                        try
                        {
                            var h = it.Sprite.GetHandle();
                            var s = h?.Object;
                            if (s != null) { aspects.Add(s.rect.width / s.rect.height); gameAspects.Add($"{it.ItemName} {s.rect.width:0}x{s.rect.height:0}"); }
                            h?.Release();
                        }
                        catch (Exception) { }
                    }
                }
            }

            // ---- one of the game's own sandbox levels
            var indoor = all.FirstOrDefault(d => d != null && d.Guid == Registration.BorrowedGuid && !Registration.Defs.ContainsValue(d));
            Check("stock Indoor Range found", indoor != null, indoor != null ? $"'{indoor.Name}' guid {indoor.Guid}" : "no SceneDef with guid " + Registration.BorrowedGuid);
            if (indoor == null) { Summary(); finished = true; yield break; }
            Stage("loading the Indoor Range", 90f);
            float tl = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(indoor, indoor.GameMode != null && indoor.GameMode.KeepPlayerStateFromHub, true);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && !InHub()) && Time.realtimeSinceStartup - tl < 300f) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(3f);
            Check("Indoor Range loaded", Settled() && !InHub() && LevelBuilder.Current == null && LevelBuilder.Kit == null,
                  $"{Time.realtimeSinceStartup - tl:F0} s; nothing of the mod built before anything is spawned: level {LevelBuilder.Current != null}, kit {LevelBuilder.Kit != null}");

            Stage("the Thing Flinger from the Vendo", 240f);
            var spawner = FindObjectsByType<VendoSpawner>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(s => s != null && s.VendOS != null && s.VendOS.Vendo != null);
            bool visible = false; string vis = "no Vendo item spawner in the level";
            if (spawner != null)
            {
                try { visible = spawner.ShouldItemBeVisible(sp); vis = $"ItemSpawner on {spawner.VendOS.Vendo.name}: shown {visible} (sandbox {spawner.VendOS.InSandboxMode}, resources {spawner.VendOS.UseResources})"; }
                catch (Exception e) { vis = "ShouldItemBeVisible: " + e.Message; }
            }
            Check("the Vendo of a game's own sandbox level shows it", spawner != null && visible, vis);
            if (spawner == null) { Summary(); finished = true; yield break; }

            // the icon: drawn the first time the Vendo shows the entry (here asked for directly), then kept
            if (VendoFlinger.Icon == null) StartCoroutine(VendoFlinger.MakeIcon());
            float tc = Time.realtimeSinceStartup;
            while (VendoFlinger.Icon == null && Time.realtimeSinceStartup - tc < 90f) yield return null;
            string iconPath = Path.Combine(Plugin.CacheDir, VendoFlinger.IconFile);
            string iconDetail = VendoFlinger.IconState;
            bool iconOk = false;
            if (VendoFlinger.Icon != null && File.Exists(iconPath))
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(t, File.ReadAllBytes(iconPath), false))
                {
                    var px = t.GetPixels32();
                    var corner = px[2 * t.width + 2];
                    int differs = px.Count(p => System.Math.Abs(p.r - 134) + System.Math.Abs(p.g - 134) + System.Math.Abs(p.b - 132) > 60);
                    float share = (float)differs / px.Length;
                    float black = differs > 0 ? (float)px.Count(p => p.r < 6 && p.g < 6 && p.b < 6) / differs : 1f;
                    iconOk = t.width == VendoFlinger.IconW && t.height == VendoFlinger.IconH && System.Math.Abs(corner.r - 134) < 12 && System.Math.Abs(corner.b - 132) < 12 && share > 0.04f && share < 0.8f && black < 0.25f;
                    iconDetail += $"; {t.width}x{t.height}, corner {corner}, item and shadow cover {share * 100:F1} % (pass 4-80 %), pure black {black * 100:F1} % of it (pass under 25 %)";
                    try { File.Copy(iconPath, Path.Combine(_out, "F45_vendo_thing_flinger_icon.png"), true); } catch (Exception) { }
                }
                Destroy(t);
            }
            Check("its icon in the Vendo's style (2:1, gray ground, the item drawn)", iconOk, iconDetail);
            // 4.3: the same shape as the game's own pictures in the same list, drawn as they are for the Vendo's 3:1 item
            // page, and 4.2's picture (true to 2:1, shown stretched) gone from the cache
            float ours = VendoFlinger.Icon != null ? VendoFlinger.Icon.rect.width / VendoFlinger.Icon.rect.height : 0f;
            bool oldGone = VendoFlinger.OldIconFiles.All(o => !File.Exists(Path.Combine(Plugin.CacheDir, o)));
            Check("its icon has the aspect of the game's own item icons in the same list", aspects.Count > 0 && aspects.All(x => Mathf.Abs(x - ours) < 0.01f) && oldGone,
                  $"ours {(VendoFlinger.Icon != null ? $"{VendoFlinger.Icon.rect.width:0}x{VendoFlinger.Icon.rect.height:0}" : "none")} ({ours:0.###}:1), drawn for {VendoFlinger.IconShownAspect:0}:1 as shown on the item page; " +
                  $"the game's in Tools and Toys: {(gameAspects.Count == 0 ? "none read" : string.Join(", ", gameAspects.ToArray()))}; {string.Join(", ", VendoFlinger.OldIconFiles)} gone {oldGone}; framing: {VendoFlinger.IconFraming}");
            // 4.3: with the icons drawn and 4.2's deleted, the start-up check (the same call FirstRun.Start makes) still
            // judges the cache good, so the next start does not convert again (4.3.0's first runs did)
            {
                string cacheWhy = CacheStore.Check(Plugin.CacheDir, Plugin.CacheFormat, Plugin.MinExtractor, out var man);
                var runListed = man?.files?.Keys.Where(CacheStore.IsRunTimeFile).ToList() ?? new List<string>();
                var icons = Directory.Exists(Plugin.CacheDir) ? Directory.GetFiles(Plugin.CacheDir, "vendo_*.png").Select(Path.GetFileName).ToList() : new List<string>();
                Check("after the icons were drawn, the cache still passes the start-up check (no conversion at the next start)", cacheWhy == null,
                      $"{cacheWhy ?? "good"}; icons in the cache folder: {(icons.Count == 0 ? "none" : string.Join(", ", icons.ToArray()))}; run-time files the manifest lists (not checked): {(runListed.Count == 0 ? "none" : string.Join(", ", runListed.ToArray()))}");
            }

            // 4.3: SpawnR's screen with the entry, its folder and its page, for the README
            Stage("SpawnR pictures", 60f);
            yield return StartCoroutine(SpawnRPicture(spawner, new[] { sp }, false, "spawnr_list"));
            yield return StartCoroutine(SpawnRPicture(spawner, new[] { sp }, true, "spawnr_item"));

            // spawn through the Vendo's own code (what its Spawn button calls)
            Stage("the Thing Flinger from the Vendo", 240f);
            int before = VendoFlinger.Spawns;
            float ts = Time.realtimeSinceStartup;
            try { spawner.SpawnItem(def); } catch (Exception e) { Log("ItemSpawner.SpawnItem: " + e.Message); }
            while (VendoFlinger.Spawns == before && VendoFlinger.SpawnFailures == 0 && Time.realtimeSinceStartup - ts < 60f) yield return null;
            var f = VendoFlinger.Live.LastOrDefault(x => x != null);
            var kit = LevelBuilder.Kit;
            Check("spawned from the Vendo: built by this level's kit", f != null && kit != null && kit.KitMode && kit.KitReady && f.B == kit && f.FromVendo && f.gameObject.scene == UnityEngine.SceneManagement.SceneManager.GetActiveScene(),
                  f == null ? "no thrower (" + VendoFlinger.LastError + ")" : $"{VendoFlinger.LastSpawn}; kit: {kit?.KitNote}; {Time.realtimeSinceStartup - ts:F1} s");
            if (f == null) { Summary(); finished = true; yield break; }
            var v = VendoFlinger.PlacedVendo;
            var vt = v != null ? v.transform : null;
            float ahead = vt != null ? Vector3.Dot(f.transform.position - vt.position, vt.forward) : 0f;
            float facing = vt != null ? Vector3.Angle(Flat(f.transform.forward), Flat(vt.forward)) : 180f;
            float upright = Vector3.Angle(f.transform.up, Vector3.up);
            Check("it stands in front of the Vendo, facing away from it, upright, on the ground", v != null && ahead > 0.3f && facing < 2f && upright < 2f && VendoFlinger.PlacedOnGround,
                  $"{VendoFlinger.PlaceNote}; {ahead:F2} m in front of the Vendo's origin, {facing:F1} degrees from its facing, {upright:F1} degrees from upright");
            Check("placed clear of the Vendo's spawn shelf fully out", VendoFlinger.ShelfNote.StartsWith("spawn shelf", StringComparison.Ordinal) && VendoFlinger.ShelfReached > 0f,
                  VendoFlinger.ShelfNote);
            var rest0 = f.transform.position;
            yield return StartCoroutine(WaitGame(2f));
            float drop = rest0.y - f.transform.position.y;
            Check("it stays where it was put (2 s)", f != null && Mathf.Abs(drop) < 0.15f && f.RB != null && !f.RB.isKinematic,
                  $"moved {Vector3.Distance(rest0, f.transform.position):F3} m (down {drop:F3} m), speed {(f.RB != null ? f.RB.linearVelocity.magnitude : -1f):F2} m/s, kinematic {(f.RB != null && f.RB.isKinematic)}");
            int buttons = f.Info.nodes.Count(nd => nd.button != null);
            var g = f.GetComponent<F45Grabbable>();
            Check("its panel and state as the level's thrower, loaded with a clay pigeon", f.Canvas != null && f.Buttons.Count == buttons && f.Sets.Count == 7 && f.HasScanned && !f.Running &&
                  f.Label != null && f.Label.text == "Scanned Object: Clay Pigeon Small" && f.BtnStartNow != null && f.BtnStartNow.activeSelf && f.BtnStop != null && !f.BtnStop.activeSelf && g != null && g.Interactable != null,
                  $"canvas {(f.Canvas != null)}, {f.Buttons.Count} of {buttons} buttons, {f.Sets.Count} button sets, label '{f.Label?.text}', START NOW shown {f.BtnStartNow?.activeSelf}, STOP shown {f.BtnStop?.activeSelf}, running {f.Running}, grabbable {(g != null && g.Interactable != null)}; elevation {f.Elevation}, velocity {f.Velocity}, wave size {f.WaveSize}");
            Stage("pictures", 120f);
            var ff = Flat(f.transform.forward);
            yield return StartCoroutine(Picture(kit, "vendo_flinger", f.transform.position - ff * 1.6f + Vector3.up * 1.5f, f.transform.position + Vector3.up * 0.7f, 60f));

            Stage("throwing a clay pigeon", 120f);
            // the Indoor Range has walls overhead near its Vendo: the thrower is turned (as a player would turn it) to the
            // first heading whose launch path is clear for 3 m, so the clay pigeon is not broken by a wall before the shot
            {
                var pivot = f.transform.position; var m0 = f.Muzzle.position - pivot; var d0 = f.Muzzle.forward;
                string turned = "no clear heading found, left as placed";
                foreach (float yaw in new[] { 0f, 90f, -90f, 180f, 45f, -45f, 135f, -135f })
                {
                    var rotY = Quaternion.AngleAxis(yaw, Vector3.up) * f.transform.rotation;
                    var turn = Quaternion.AngleAxis(yaw, Vector3.up); var from = pivot + turn * m0; var launch = turn * d0;
                    bool hit = Physics.SphereCastAll(from, 0.2f, launch, 3f, ~0, QueryTriggerInteraction.Ignore).Any(h => h.collider != null && !h.collider.transform.IsChildOf(f.transform));
                    if (hit) continue;
                    if (yaw != 0f)
                    {
                        f.transform.rotation = rotY;
                        if (f.RB != null) { f.RB.rotation = rotY; f.RB.linearVelocity = Vector3.zero; f.RB.angularVelocity = Vector3.zero; }
                        Physics.SyncTransforms();
                    }
                    turned = (yaw == 0f ? "clear as placed" : $"turned {yaw:0} degrees for a clear path") + $", muzzle {from} throwing along {launch}";
                    break;
                }
                Log("the launch path: " + turned);
                yield return StartCoroutine(WaitGame(0.5f));
            }
            yield return StartCoroutine(WaitReady(f, true));
            var pb = f.BtnStartNow != null ? f.BtnStartNow.GetComponent<F45PanelButton>() : null;
            int fired = f.Thrown;
            bool pressed = PressUi(f, pb, out var why);
            if (!pressed) { Log("START NOW through the UI ray: " + why + "; pressed through the button's call instead"); f.Call("Button_StartNow", 0); }
            float tt = Time.realtimeSinceStartup;
            while (f.Thrown == fired && Time.realtimeSinceStartup - tt < 10f) yield return null;
            var clay = f.LastThrown;
            Vector3 p0 = clay != null ? clay.transform.position : Vector3.zero;
            var prop = clay != null ? clay.GetComponent<F45Prop>() : null;
            var shatter = clay != null ? clay.GetComponent<F45Shatter>() : null;
            yield return StartCoroutine(WaitGame(0.25f));
            float moved = clay != null ? Vector3.Distance(p0, clay.transform.position) : 0f;
            var crb = clay != null ? clay.GetComponent<Rigidbody>() : null;
            Check("START NOW throws a clay pigeon that exists and flies", clay != null && prop != null && prop.Id == VendoFlinger.ClayId && shatter != null && moved > 1f && crb != null && !crb.isKinematic && crb.linearVelocity.magnitude > 2f,
                  $"pressed through the UI ray {(pressed ? why : "no (" + why + "), so through the button's call")}; thrown {f.Thrown - fired}; {(clay == null ? "no copy" : $"{prop?.DisplayName} moved {moved:F2} m in 0.25 s, speed {crb?.linearVelocity.magnitude:F1} m/s (launch {f.LastLaunchVelocity.magnitude:F1}), breakable {(shatter != null)}")}");
            if (clay != null && shatter != null && !shatter.Shattered)
            {
                int sounds = F45Sfx.Played, fx = F45Fx.Spawned;
                var col = clay.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                if (col != null) Shoot(col, col.bounds.center + Vector3.right * 3f, 0.0149f, 253f);
                yield return StartCoroutine(WaitGame(0.3f));
                Check("a .45 breaks the thrown clay pigeon (shards, dust, sound)", shatter != null && shatter.Shattered && F45Fx.Spawned > fx && F45Sfx.Played > sounds,
                      $"shattered {shatter?.Shattered}, {shatter?.Shards.Count} shards, effects {F45Fx.Spawned - fx}, sounds {F45Sfx.Played - sounds}; relay {F45HitRelay.Last}");
            }
            else Check("a .45 breaks the thrown clay pigeon (shards, dust, sound)", false, clay == null ? "no clay pigeon" : "it broke before the shot (" + shatter?.LastCollision + ")");
            yield return StartCoroutine(WaitIdle(f));

            // ---- the wrist menu's Clear Everything removes it, as the game's items
            Stage("Clear Everything", 30f);
            try { Items.ClearUnequippedItems(); } catch (Exception e) { Log("Items.ClearUnequippedItems: " + e.Message); }
            yield return null; yield return null;
            Check("the wrist menu's Clear Everything removes it", f == null && VendoFlinger.Live.Count(x => x != null) == 0, $"{VendoFlinger.Cleared} removed so far, {VendoFlinger.Live.Count(x => x != null)} left");

            // ---- a second one, throwing while the level is left
            before = VendoFlinger.Spawns;
            try { spawner.SpawnItem(def); } catch (Exception e) { Log("ItemSpawner.SpawnItem: " + e.Message); }
            ts = Time.realtimeSinceStartup;
            while (VendoFlinger.Spawns == before && Time.realtimeSinceStartup - ts < 30f) yield return null;
            var f2 = VendoFlinger.Live.LastOrDefault(x => x != null);
            if (f2 != null) { yield return StartCoroutine(WaitReady(f2, true)); f2.Call("Button_StartNow", 0); yield return StartCoroutine(WaitGame(0.5f)); }
            Check("a second one spawns at once from the same kit", f2 != null && f2.B == kit && f2.Thrown > 0, f2 == null ? "none" : $"{VendoFlinger.LastSpawn}; thrown {f2.Thrown}");
            var created = new List<UnityEngine.Object>(kit != null ? kit.Created : new List<UnityEngine.Object>());

            Stage("returning to the Hub");
            float tr = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(CommonSceneDefs.Hub, keepPlayerState: false, keepPlayerHealth: false);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && InHub()) && Time.realtimeSinceStartup - tr < 300f) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(4f);
            Check("back in the Hub", InHub(), $"{Time.realtimeSinceStartup - tr:F0} s");
            var flingers = FindObjectsByType<F45Flinger>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var props = FindObjectsByType<F45Prop>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var panelButtons = FindObjectsByType<F45PanelButton>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            int left = created.Count(o => o != null);
            Check("nothing of the Thing Flinger left after the level is left", LevelBuilder.Kit == null && flingers.Length == 0 && props.Length == 0 && panelButtons.Length == 0 && left == 0 && VendoFlinger.Live.Count(x => x != null) == 0,
                  $"kit {(LevelBuilder.Kit == null ? "gone" : "still there")}, {flingers.Length} throwers, {props.Length} props or thrown copies, {panelButtons.Length} panel buttons, {left} of {created.Count} created assets alive");
            Check("still listed in the Vendo", ItemDb.GetAllItems().Contains(def) && VendoFlinger.Icon != null, $"{ItemDb.GetAllItems().Count} items, icon {(VendoFlinger.Icon != null)}");
            Summary();
            finished = true;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        /// <summary>4.3, for the README: the Vendo's SpawnR, opened through the Vendo's own navigation, showing the folder of
        /// the first of these items scrolled to them (itemPage false) or that item's page, and a picture of the whole
        /// screen straight on: F45_&lt;test&gt;_&lt;name&gt;.png. SpawnR is left on the Vendo's home screen afterwards.</summary>
        IEnumerator SpawnRPicture(VendoSpawner s, IList<ItemSpawnerDef> items, bool itemPage, string name)
        {
            var os = s.VendOS;
            string note;
            try
            {
                // the first opening makes SpawnR's folder provider, filled asynchronously (ItemSpawner.Opened)
                if (!s.IsCurrentApp) os.NavigateAppState(s, null);
                note = "opened";
            }
            catch (Exception e) { Log($"SpawnR {name}: opening failed: {e.Message}"); yield break; }
            float t0 = Time.realtimeSinceStartup;
            while (s.Loading && Time.realtimeSinceStartup - t0 < 30f) yield return null;
            try
            {
                s.GoToItem(items[0].Item);      // what the game does for an item: its folder and its page
                var at = os.CurrentAppState as VendoSpawner.ArmoryAppState;
                if (!itemPage && at != null && at.Directory != null)
                {
                    os.NavigateAppState(s, new VendoSpawner.ArmoryAppState(at.Directory, null));
                    // the list as DirectoryItemSpawnerPage.Open orders it (an up entry, the folders that show something,
                    // the folders' items, then the folder's own), scrolled to the row of the first of these items
                    int first = items.Select(x => ListIndex(s, at.Directory, x)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
                    var scroll = s.GetComponentsInChildren<UnityEngine.UI.LoopScrollRectBase>(false).FirstOrDefault();
                    if (scroll != null && first >= 0) scroll.RefillCells(first);
                    note = $"folder '{at.Directory.Name}', the first of {items.Count} at list index {first} of {(scroll != null ? scroll.totalCount : -1)}";
                }
                else note = $"item page of '{items[0].ItemName}'" + (at == null ? " (no armory state)" : "");
            }
            catch (Exception e) { Log($"SpawnR {name}: navigating failed: {e.Message}"); yield break; }
            yield return new WaitForSecondsRealtime(2f);      // the item pictures load asynchronously
            // the screen: the VendOS canvas, filling the frame with a little margin
            var rt = os.Canvas != null ? os.Canvas.transform as RectTransform : null;
            if (rt == null) { Log($"SpawnR {name}: no VendOS canvas"); yield break; }
            var c = new Vector3[4]; rt.GetWorldCorners(c);
            var center = (c[0] + c[2]) * 0.5f;
            float h = Vector3.Distance(c[0], c[1]), w = Vector3.Distance(c[1], c[2]);
            const float fov = 30f;
            float tan = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            float dist = Mathf.Max(h * 0.5f / tan, w * 0.5f / (tan * 16f / 9f)) * 1.06f;
            Log($"SpawnR {name}: {note}; screen {w:F2} x {h:F2} m, camera {dist:F2} m away");
            yield return StartCoroutine(Picture(null, name, center - rt.forward * dist, center, fov));
            try { os.NavigateHome(); } catch (Exception) { }
        }

        static int ListIndex(VendoSpawner s, Footlong.VendOS.ItemSpawner.IItemSpawnerDirectory dir, ItemSpawnerDef item)
        {
            var seen = new HashSet<ItemSpawnerDef>(); var list = new List<ItemSpawnerDef>(); int folders = 0;
            foreach (var d in dir.ChildDirectories)
            {
                var sub = new List<ItemSpawnerDef>(); CollectShown(s, d, seen, sub);
                if (sub.Count == 0) continue;
                folders++;
                if (s.AddItemsToParentDirectories) list.AddRange(sub);
            }
            foreach (var it in dir.ChildItems) if (s.ShouldItemBeVisible(it) && seen.Add(it)) list.Add(it);
            int i = list.IndexOf(item);
            return i < 0 ? -1 : (dir.Parent != null ? 1 : 0) + folders + i;
        }

        static void CollectShown(VendoSpawner s, Footlong.VendOS.ItemSpawner.IItemSpawnerDirectory d, HashSet<ItemSpawnerDef> seen, List<ItemSpawnerDef> into)
        {
            foreach (var c in d.ChildDirectories) CollectShown(s, c, seen, into);
            foreach (var it in d.ChildItems) if (s.ShouldItemBeVisible(it) && seen.Add(it)) into.Add(it);
        }
    }
}

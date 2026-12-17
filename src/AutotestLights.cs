// 4.3 self-test of H3VR's flashlights in the Vendo (src/Lights.cs, src/VendoLights.cs), started with
// `-f45-autotest lights`: in the Hub, the six entries in the content system and in the Vendo's list beside the game's
// lasers; in the game's own Indoor Range, their icons, each one spawned through the Vendo's own ItemSpawner.SpawnItem,
// switched on and off by H3VR's rule (the Light's state and values against H3VR's stored ones, the click sounds), the
// long press, attached to a rail of a game's M4A1 by the game's own Attachment.TryAttach and detached again, held in a
// hand with the borrowed pose, in the player's storage as the game's laser (AutotestLightStorage.cs), and removed by
// Clear Everything; then in this mod's night level, one spawned there, its beam on the ground, and left in a pocket; and
// after the return to the Hub, that nothing of them is left. Waits are in game time with
// real-time limits, as in the other stages.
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
        const string GunRef = "extref://footlong.base/M4A1";
        static int indexClicks;
        static void CountIndexClick(Attachment __instance) { if (__instance != null && __instance.GetComponent<F45Light>() != null) indexClicks++; }

        /// <summary>the game's own pictures of its rail lasers (their ItemSpawnerDef sprites), written as PNG beside ours</summary>
        string DumpGameIcons()
        {
            var notes = new List<string>();
            foreach (var r in VendoLights.FolderFrom)
            {
                try
                {
                    var item = ExternalReference<ItemDef>.Create(r).GetAsset();
                    if (item == null || !item.TryGetProperty<ItemSpawnerDef>(out var sp) || sp.Sprite == null) continue;
                    var h = sp.Sprite.GetHandle("F45 autotest", "AutotestLights.cs", 0);
                    var spr = h?.Object;
                    if (spr == null) { h?.Release(); continue; }
                    var rect = spr.textureRect;
                    var rt = RenderTexture.GetTemporary(spr.texture.width, spr.texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(spr.texture, rt);
                    var prev = RenderTexture.active; RenderTexture.active = rt;
                    var t = new Texture2D((int)rect.width, (int)rect.height, TextureFormat.RGBA32, false);
                    t.ReadPixels(new Rect(rect.x, rect.y, rect.width, rect.height), 0, 0, false); t.Apply(false);
                    RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
                    string name = r.Substring(r.LastIndexOf('/') + 1);
                    File.WriteAllBytes(Path.Combine(_out, "F45_game_icon_" + name + ".png"), t.EncodeToPNG());
                    Destroy(t);
                    h.Release();
                    notes.Add("F45_game_icon_" + name + ".png");
                }
                catch (Exception e) { notes.Add(r + ": " + e.Message); }
            }
            return notes.Count == 0 ? "none written" : string.Join(", ", notes.ToArray());
        }

        /// <summary>a fir's LOD0 mesh from the cache: its red channel at the lowest and highest 5 % of its vertices</summary>
        static bool WindMask(out string note)
        {
            try
            {
                var d = Plugin.Scene;
                var wind = d.meshes.Where(m => m.wind).ToList();
                var r = d.renderers.FirstOrDefault(x => x.name != null && x.name.StartsWith("Fir_03_Medium") && x.mesh >= 0 && d.meshes[x.mesh].wind && (x.lod == null || x.lod.Length < 2 || x.lod[1] == 0));
                if (r == null) { note = $"{wind.Count} meshes with a wind mask; no Fir_03_Medium LOD0 among them"; return false; }
                var mi = d.meshes[r.mesh];
                var blob = new byte[mi.len];
                using (var fs = new FileStream(Path.Combine(Plugin.CacheDir, "meshes.bin"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    fs.Seek(mi.off, SeekOrigin.Begin);
                    int got = 0; while (got < blob.Length) { int k = fs.Read(blob, got, blob.Length - got); if (k <= 0) break; got += k; }
                }
                var local = new MeshInfo { id = mi.id, name = mi.name, off = 0, len = mi.len, v = mi.v, i = mi.i, flags = mi.flags, sub = mi.sub, bounds = mi.bounds };
                int co = CacheFormat.ColorOffset(local);
                var m = CacheFormat.Decode(blob, local);
                var order = Enumerable.Range(0, mi.v).OrderBy(i => m.Pos[i * 3 + 1]).ToList();
                int n = System.Math.Max(1, mi.v / 20);
                float lo = order.Take(n).Average(i => blob[co + i * 4] / 255f), hi = order.Skip(mi.v - n).Average(i => blob[co + i * 4] / 255f);
                // 2.11.1: graded as in H3VR (2.11.0 kept only 0 or 1): the middle fifth by height in between, many values
                float mid = order.Skip(2 * mi.v / 5).Take(System.Math.Max(1, mi.v / 5)).Average(i => blob[co + i * 4] / 255f);
                int levels = Enumerable.Range(0, mi.v).Select(i => blob[co + i * 4]).Distinct().Count();
                note = $"{wind.Count} meshes, {wind.Sum(x => (long)x.v) * 4 / 1048576.0:F1} MB of colors; {r.name} ({mi.v} vertices): red {lo:F2} at the lowest 5 %, {mid:F2} in the middle fifth, {hi:F2} at the top 5 % " +
                       $"(pass: under 0.1, 0.15 to 0.85, over 0.9), {levels} distinct values (pass at least 16); {d.materials.Count(x => x.shader != null && x.shader.StartsWith("NatureManufacture"))} tree materials";
                return co >= 0 && lo < 0.1f && hi > 0.9f && mid > 0.15f && mid < 0.85f && levels >= 16;
            }
            catch (Exception e) { note = e.GetType().Name + ": " + e.Message; return false; }
        }

        IEnumerator LightsRun(List<SceneDef> all)
        {
            Stage("the flashlights in the Vendo's list", 60f);
            var doc = F45Lights.Doc;
            Check("the cache holds H3VR's six flashlights", doc != null && doc.lights.Count == 6 && doc.lights.All(l => l.settings.Count == 4 && l.light != null),
                  doc == null ? "none (" + (F45Lights.DocError ?? VendoLights.LastError) + ")" : string.Join(", ", doc.lights.Select(l => $"{l.name} ({l.id}, {l.renderers.Count} renderers, {l.colliders.Count} colliders, settings {string.Join("/", l.settings.Select(s => s.name).ToArray())})").ToArray()));
            // 4.3 also keeps H3VR's tree colors (the wind mask) in the cache, off the meshes: a fir's red is about 0 at its
            // foot and over 0.9 at its top (the level's pictures in the day self-test show that the trees look as before)
            Check("the cache holds H3VR's wind mask for the trees", WindMask(out string windNote), windNote);
            if (doc == null || VendoLights.Defs.Count == 0) { Summary(); finished = true; yield break; }
            var items = ContentLoadManager.GetAssetsOfType<ItemDef>().ToList();
            var bad = doc.lights.Where(l => !VendoLights.Defs.TryGetValue(l.id, out var d) || !items.Contains(d) || ExternalReference<ItemDef>.Create(VendoLights.RefOf(l)).GetAsset() != d).Select(l => l.name).ToList();
            Check("each registered as an item", bad.Count == 0, bad.Count == 0 ? $"{VendoLights.Defs.Count} items, {VendoLights.Registrations} registration(s), e.g. {VendoLights.RefOf(doc.lights[0])}" : "missing: " + string.Join(", ", bad.ToArray()));
            var prov = new FolderProvider();
            var init = prov.Initialize();
            float ti = Time.realtimeSinceStartup;
            while (!init.IsCompleted && Time.realtimeSinceStartup - ti < 30f) yield return null;
            var laser = ExternalReference<ItemDef>.Create(VendoLights.FolderFrom[0]).GetAsset();
            ItemSpawnerDef laserSp = null;
            var laserDir = laser != null && laser.TryGetProperty(out laserSp) && init.IsCompleted ? prov.GetDirectoryForItem(laserSp) : null;
            var where = new List<string>();
            bool allListed = true;
            foreach (var l in doc.lights)
            {
                var sp = VendoLights.Defs[l.id].GetProperty<ItemSpawnerDef>();
                var dir = init.IsCompleted ? prov.GetDirectoryForItem(sp) : null;
                bool ok = dir != null && dir.ChildItems.Contains(sp) && sp.ItemName == l.name && !sp.IsHidden && sp.Type == ItemSpawnerDef.ItemType.Attachment && (laserDir == null || dir == laserDir);
                allListed &= ok;
                var path = new List<string>();
                for (var x = dir; x != null; x = x.Parent) path.Insert(0, x.Name);
                where.Add($"{sp.ItemName}: {(dir == null ? "not listed" : string.Join(" > ", path.ToArray()))}");
            }
            Check("the Vendo lists all six beside the game's lasers", allListed && laserDir != null,
                  $"folders {VendoLights.FolderUsed}; the game's Laser_Nstar under {(laserDir != null ? laserDir.Name : "not found")}; {string.Join("; ", where.ToArray())}");
            // 4.3 fix: the names H3VR's own spawner shows (the owner's list), in the list and in the item's description, by ItemID
            {
                var want = new[] { "Tactical Flashlight", "Klashlight", "SureGlow Light", "Compact Flashlight 1", "Compact Flashlight 2", "Scout Flashlight" };
                var spawners = doc.lights.Select(l => VendoLights.Defs.TryGetValue(l.id, out var d) ? d.GetProperty<ItemSpawnerDef>() : null).ToList();
                bool namesOk = spawners.All(sp => sp != null) && want.All(n => spawners.Count(sp => sp.ItemName == n) == 1) && spawners.Count == want.Length &&
                               doc.lights.All(l => VendoLights.Defs[l.id].GetProperty<ItemSpawnerDef>().ItemName == F45Lights.ShownNames[l.id] && VendoLights.Defs[l.id].GetProperty<ItemSpawnerDef>().Description.Contains(F45Lights.ShownNames[l.id]));
                Check("the six show the names of H3VR's own spawner, in the list and in their descriptions", namesOk,
                      "in the Vendo's order: " + string.Join(", ", doc.lights.Select(l => $"{l.id} '{(VendoLights.Defs.TryGetValue(l.id, out var d) ? d.GetProperty<ItemSpawnerDef>().ItemName : "missing")}'").ToArray()));
            }
            // the owner's name for that folder, in the tree, the breadcrumbs, and the page titles (all of them ask the
            // provider's Directory.Name), with the folder's reference id unchanged
            var rf = VendoLights.RenamedFolder;
            Check("the lasers' folder is shown as \"Lasers and Lights\", its reference id unchanged", rf != null && laserDir != null && laserDir.Name == VendoLights.FolderShownName &&
                  VendoLights.ShownName(rf) == VendoLights.FolderShownName && rf.RefId.RefId != null && VendoLights.FolderUsed.Contains(rf.RefId.RefId),
                  $"{VendoLights.FolderNameNote}; the Vendo's tree shows '{laserDir?.Name}'; reference id {rf?.RefId.RefId}");

            // ---- the game's own Indoor Range
            var indoor = all.FirstOrDefault(d => d != null && d.Guid == Registration.BorrowedGuid && !Registration.Defs.ContainsValue(d));
            Check("stock Indoor Range found", indoor != null, indoor != null ? $"'{indoor.Name}'" : "no SceneDef with guid " + Registration.BorrowedGuid);
            if (indoor == null) { Summary(); finished = true; yield break; }
            Stage("loading the Indoor Range", 300f);
            float tl = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(indoor, indoor.GameMode != null && indoor.GameMode.KeepPlayerStateFromHub, true);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && !InHub()) && Time.realtimeSinceStartup - tl < 300f) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(3f);
            Check("Indoor Range loaded, nothing of the lights made yet", Settled() && !InHub() && F45LightKit.Current == null,
                  $"{Time.realtimeSinceStartup - tl:F0} s; light kit {(F45LightKit.Current != null ? "already there" : "none")}");
            var spawner = FindObjectsByType<VendoSpawner>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(s => s != null && s.VendOS != null && s.VendOS.Vendo != null);
            bool visible = false;
            try { visible = spawner != null && doc.lights.All(l => spawner.ShouldItemBeVisible(VendoLights.Defs[l.id].GetProperty<ItemSpawnerDef>())); } catch (Exception e) { Log("ShouldItemBeVisible: " + e.Message); }
            Check("the Vendo of a game's own sandbox level shows them", spawner != null && visible, spawner == null ? "no Vendo item spawner" : $"on {spawner.VendOS.Vendo.name}, sandbox {spawner.VendOS.InSandboxMode}");
            if (spawner == null) { Summary(); finished = true; yield break; }

            // ---- the icons, drawn the way the Vendo asks for them, then kept
            Stage("the icons", 300f);
            // drawn again now (a picture kept from an earlier start is not measured)
            foreach (var l in doc.lights)
            {
                VendoLights.Icons.Remove(l.id);
                try { File.Delete(Path.Combine(Plugin.CacheDir, VendoLights.IconFile(l))); } catch (Exception) { }
            }
            foreach (var l in doc.lights) VendoLights.Request(l);
            float tc = Time.realtimeSinceStartup;
            while (doc.lights.Any(l => !VendoLights.Icons.ContainsKey(l.id)) && Time.realtimeSinceStartup - tc < 180f) yield return null;
            var iconNotes = new List<string>(); bool iconsOk = true;
            foreach (var l in doc.lights)
            {
                string p = Path.Combine(Plugin.CacheDir, VendoLights.IconFile(l));
                VendoLights.Icons.TryGetValue(l.id, out var s);
                VendoLights.IconStates.TryGetValue(l.id, out var st);
                bool ok = false;
                if (s != null && File.Exists(p))
                {
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (ImageConversion.LoadImage(t, File.ReadAllBytes(p), false))
                    {
                        var px = t.GetPixels32();
                        var corner = px[2 * t.width + 2];
                        float share = (float)px.Count(q => System.Math.Abs(q.r - 134) + System.Math.Abs(q.g - 134) + System.Math.Abs(q.b - 132) > 60) / px.Length;
                        // lit: an unlit item draws pure black (the first 4.3 pictures in the Indoor Range)
                        int item = px.Count(q => System.Math.Abs(q.r - 134) + System.Math.Abs(q.g - 134) + System.Math.Abs(q.b - 132) > 60);
                        float black = item > 0 ? (float)px.Count(q => q.r < 6 && q.g < 6 && q.b < 6) / item : 1f;
                        ok = t.width == VendoFlinger.IconW && t.height == VendoFlinger.IconH && System.Math.Abs(corner.r - 134) < 12 && share > 0.03f && share < 0.85f && black < 0.25f;
                        st += $"; corner {corner}, item and shadow {share * 100:F1} %, pure black {black * 100:F1} % of it (pass under 25 %)";
                        try { File.Copy(p, Path.Combine(_out, "F45_" + VendoLights.IconFile(l)), true); } catch (Exception) { }
                    }
                    Destroy(t);
                }
                iconsOk &= ok;
                iconNotes.Add($"{l.name}: {(ok ? "ok" : "NOT ok")} ({st})");
            }
            Check("an icon in the Vendo's style for each", iconsOk, string.Join("; ", iconNotes.ToArray()));
            // as the game's laser pictures: a straight side view, the emitter end to the left, the item 83 % of the height
            // or, when long, at most 92 % of the width; the game's own pictures written beside ours for comparison
            var framing = new List<string>(); bool framed = true;
            foreach (var l in doc.lights)
            {
                bool has = VendoLights.IconFills.TryGetValue(l.id, out var fill) & VendoLights.IconEmitterX.TryGetValue(l.id, out var ex);
                bool ok = has && ex < 0.5f && (System.Math.Abs(fill.y - VendoLights.IconFill) < 0.06f || System.Math.Abs(fill.x - VendoLights.IconFillWidth) < 0.06f) && fill.x <= VendoLights.IconFillWidth + 0.04f;
                framed &= ok;
                framing.Add(has ? $"{l.name}: width {fill.x * 100:F0} %, height {fill.y * 100:F0} %, emitter at {ex * 100:F0} % from the left{(ok ? "" : " (NOT as the game's)")}" : $"{l.name}: not measured");
            }
            var gameIcons = DumpGameIcons();
            Check("the icons are drawn as the game's laser pictures (side view, emitter left, framed alike)", framed && VendoLights.IconYaw == 90f && VendoLights.IconPitch == 0f,
                  $"camera yaw {VendoLights.IconYaw}, pitch {VendoLights.IconPitch}; {string.Join("; ", framing.ToArray())}; the game's pictures for comparison: {gameIcons}");

            // 4.3: SpawnR's screen with the six entries in their folder, and one light's page, for the README
            Stage("SpawnR pictures", 60f);
            var shown = doc.lights.Select(l => VendoLights.Defs[l.id].GetProperty<ItemSpawnerDef>()).ToList();
            yield return StartCoroutine(SpawnRPicture(spawner, shown, false, "spawnr_list"));
            yield return StartCoroutine(SpawnRPicture(spawner, shown, true, "spawnr_item"));

            // ---- each light: spawned, switched on and off
            Stage("each light from the Vendo", 300f);
            var lights = new List<F45Light>();
            foreach (var l in doc.lights)
            {
                int before = VendoLights.Spawns, failed = VendoLights.SpawnFailures;
                float ts = Time.realtimeSinceStartup;
                try { spawner.SpawnItem(VendoLights.Defs[l.id]); } catch (Exception e) { Log("ItemSpawner.SpawnItem: " + e.Message); }
                while (VendoLights.Spawns == before && VendoLights.SpawnFailures == failed && Time.realtimeSinceStartup - ts < 60f) yield return null;
                yield return null;
                var fl = F45Lights.Live.LastOrDefault(x => x != null && x.Def == l);
                var att = fl != null ? fl.Att : null;
                var ap = att != null && att.AttachPoints != null && att.AttachPoints.Length == 1 ? att.AttachPoints[0] : default;
                MountTypeDef mt = null;
                bool rail = att != null && ap.Shape == AttachmentShape.Rail && ap.CompatibleMounts != null && ap.CompatibleMounts.Length == 1 && ap.CompatibleMounts[0].TryGetAsset(out mt) && mt != null;
                bool parts = fl != null && fl.GetComponent<VirtualRigidbody>() != null && fl.Inter != null && fl.GetComponent<Throwable>() != null && fl.GetComponent<Footlong.Serialization.SerializableObjectRoot>() == null;
                Check($"{l.name}: spawned from the Vendo, off, a game attachment on the 1913 rail", fl != null && !fl.IsOn && fl.SettingsIndex == 0 && rail && parts && att.UseLaserGrabWhenAttached() && fl.gameObject.scene == UnityEngine.SceneManagement.SceneManager.GetActiveScene(),
                      fl == null ? "none (" + VendoLights.LastError + ")" : $"{VendoLights.LastSpawn}; rail {rail} ({mt?.name}, footprint {ap.RailDimensions}), components {parts}, on {fl.IsOn}, grips {fl.Grips.Count} ({fl.GripNote}), {fl.Tris} triangles");
                if (fl == null) continue;
                lights.Add(fl);
                var rends = fl.GetComponentsInChildren<MeshRenderer>(true);
                var sphere = rends.FirstOrDefault(r => r.name == "Sphere");
                var cone = rends.FirstOrDefault(r => r.name == "VolumetricLight");
                var cm = cone != null ? cone.sharedMaterial : null;
                Check($"{l.name}: no full-bright lens ball, the cone is a soft transparent glow", sphere == null && (cone == null || (cm != null && cm.renderQueue >= 3000 && cm.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"))),
                      $"lens sphere {(sphere == null ? "left out" : "BUILT")} ({fl.Kit.HiddenGlows} left out so far); cone {(cone == null ? "none" : $"{cm?.shader?.name}, queue {cm?.renderQueue}, color {(cm != null && cm.HasProperty("_BaseColor") ? cm.GetColor("_BaseColor").ToString() : "-")}")}; metal maps kept on {fl.Kit.MetalRestored} material(s)");
                if (fl.RB != null) { fl.RB.isKinematic = true; }      // kept still for the checks
                // H3VR's tap (B/Y up after less than 0.6 s): Off -> the saved setting (On Low), with the click
                var on = l.settings[l.savedSetting];
                int snd = F45Lights.SoundsPlayed;
                fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f);
                yield return null;
                var L = fl.Light;
                var col = new Color(l.light.color[0], l.light.color[1], l.light.color[2], 1f);
                bool valuesOk = L != null && Mathf.Abs(L.intensity - on.intensity[0]) < 1e-4f && Mathf.Abs(L.spotAngle - on.angle[0]) < 1e-3f && Mathf.Abs(L.range - on.range) < 1e-3f &&
                                Mathf.Abs(L.color.r - col.r) < 1e-3f && Mathf.Abs(L.color.g - col.g) < 1e-3f && Mathf.Abs(L.color.b - col.b) < 1e-3f && L.type == LightType.Spot &&
                                L.innerSpotAngle > 0f && L.innerSpotAngle < L.spotAngle;
                Check($"{l.name}: a tap turns it on with H3VR's values and the click", fl.IsOn && fl.SettingsIndex == l.savedSetting && valuesOk && F45Lights.SoundsPlayed > snd,
                      $"on {fl.IsOn}, setting '{fl.Current.name}'; light {(L != null ? $"{L.type}, intensity {L.intensity} (H3VR {on.intensity[0]}), angle {L.spotAngle} (H3VR {on.angle[0]}), inner {L.innerSpotAngle:F1}, range {L.range} (H3VR {on.range}), color {L.color} (H3VR {col})" : "none")}; sound {F45Lights.LastSound}");
                snd = F45Lights.SoundsPlayed;
                fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f);
                yield return null;
                Check($"{l.name}: a second tap turns it off with the clack", !fl.IsOn && fl.SettingsIndex == 0 && fl.SavedSetting == l.savedSetting && F45Lights.SoundsPlayed > snd && fl.Light != null && !fl.Light.isActiveAndEnabled,
                      $"on {fl.IsOn}, setting {fl.SettingsIndex}, saved {fl.SavedSetting}; sound {F45Lights.LastSound}");
            }
            // 4.3: the built-in hand poses (no file in the self-test's config folder): the Tactical Flashlight and the
            // Klashlight hold with theirs, both hands as built in. The other four hold with the game laser's borrowed pose
            {
                var expected = new[] { "TacticalFlashlight", "KlashLight" };
                var laserPose = F45LightKit.Current != null && F45LightKit.Current.PoseSource != null ? F45LightKit.Current.PoseSource.mainPose : null;
                var sb = new System.Text.StringBuilder(); bool ok = lights.Count == doc.lights.Count;
                foreach (var fl in lights)
                {
                    string name = fl.Def.id + "_Grip";
                    var gp = fl.Grips.FirstOrDefault();
                    bool file = File.Exists(Path.Combine(PoseFiles.Folder, name + ".json"));
                    PoseFiles.GroupState(name, out var own, out _, out var axis, out var fromFile, out var fromBuiltIn, out _);
                    bool has = PoseFiles.BuiltIn(name, axis, out var d);
                    bool good; string note;
                    if (gp == null) { good = false; note = "no grab point"; }
                    else if (file) { good = fromFile && gp.mainPose == own; note = $"a file {name}.json in the config folder is used instead: {fromFile}"; }
                    else if (expected.Contains(fl.Def.id))
                    {
                        bool same = SamePose(own, d, out note);
                        good = has && fromBuiltIn && gp.mainPose == own && same;
                        note = $"built in {has}, used {fromBuiltIn}, pose {(gp.mainPose != null ? gp.mainPose.name : "none")}: {note}";
                    }
                    else
                    {
                        good = !has && !fromBuiltIn && laserPose != null && gp.mainPose == laserPose;
                        note = $"pose {(gp.mainPose != null ? gp.mainPose.name : "none")} (the laser's: {(laserPose != null ? laserPose.name : "not loaded")}), built in {has}";
                    }
                    ok &= good;
                    sb.Append($"{fl.Def.id}: {(good ? "ok" : "WRONG")} ({note}); ");
                }
                Check("the Tactical Flashlight and the Klashlight hold with their built-in hand poses, the other four with the game laser's", ok, sb.ToString());
            }

            // the long press: H3VR opens its settings panel (not rebuilt) and does not switch
            if (lights.Count > 0)
            {
                var fl = lights[0];
                int lp = fl.LongPresses, toggles = fl.TogglesDone;
                for (int i = 0; i < 14; i++) fl.Step(true, false, 0.05f);
                fl.Step(false, true, 0.05f);
                Check("a long press (0.6 s) does not switch it, as in H3VR", fl.LongPresses == lp + 1 && fl.TogglesDone == toggles && !fl.IsOn,
                      $"long presses {fl.LongPresses - lp}, switches {fl.TogglesDone - toggles}, on {fl.IsOn}");
            }

            // ---- on a rail of one of the game's guns, by the game's own fit
            Stage("on a gun's rail", 180f);
            var gunDef = ExternalReference<ItemDef>.Create(GunRef).GetAsset();
            GameObject gun = null; bool spawned = false;
            var head = Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
            var at = head != null ? head.position + Flat(head.forward) * 0.8f : Vector3.up;
            if (gunDef != null) SpawnInto(gunDef, at, g => { gun = g; spawned = true; });
            float tg = Time.realtimeSinceStartup;
            while (gunDef != null && !spawned && Time.realtimeSinceStartup - tg < 30f) yield return null;
            var railDef = ExternalReference<MountTypeDef>.Create(F45Lights.Rail).GetAsset();
            AttachmentMount mount = null;
            if (gun != null)
            {
                var grb = gun.GetComponent<Rigidbody>();
                if (grb != null) grb.isKinematic = true;
                var mounts = gun.GetComponentsInChildren<AttachmentMount>(true).Where(m => m.Mounts.Any(x => x.MountType == railDef && x.IsRail)).ToList();
                mount = mounts.FirstOrDefault(m => m.name.Contains("HandguardRailTop")) ?? mounts.FirstOrDefault();
            }
            Check("a game gun with a 1913 rail spawned for the test", gun != null && mount != null, gun == null ? $"no gun ({GunRef}: {(gunDef != null ? "spawn failed" : "not in the content system")})" : $"{gun.name}, rail {mount?.name}");
            if (mount != null)
                foreach (var fl in lights)
                {
                    if (fl == null) continue;
                    var att = fl.Att;
                    var mt = mount.transform;
                    if (fl.RB != null) fl.RB.isKinematic = false;
                    fl.transform.SetPositionAndRotation(mt.position + mt.up * 0.003f, mt.rotation);
                    if (fl.RB != null) { fl.RB.position = fl.transform.position; fl.RB.rotation = fl.transform.rotation; }
                    Physics.SyncTransforms();
                    bool tried = false;
                    try { tried = att.TryAttach(mount); } catch (Exception e) { Log("TryAttach: " + e.Message); }
                    yield return null; yield return null;
                    var lp = mt.InverseTransformPoint(fl.transform.position);
                    float upA = Vector3.Angle(fl.transform.up, mt.up), fwdA = Mathf.Min(Vector3.Angle(fl.transform.forward, mt.forward), Vector3.Angle(fl.transform.forward, -mt.forward));
                    var gp = fl.Grips.FirstOrDefault();
                    bool grabbable = gp == null || gp.CheckGrabEnabledModifiers();
                    Check($"{fl.Def.name}: attached to {mount.name} by the game's own fit, part of the gun, the attach sound", tried && att.Attached && att.AttachedMount == mount && Mathf.Abs(lp.x) < 0.001f && Mathf.Abs(lp.y) < 0.001f && upA < 0.5f && fwdA < 0.5f &&
                                                       fl.GetComponent<VirtualRigidbody>().IsCompound && fl.Attaches == 1 && grabbable,
                          $"TryAttach {tried}, attached {att.Attached} to {att.AttachedMount?.name}, on the rail at x {lp.x * 1000f:F1} mm, y {lp.y * 1000f:F1} mm, z {lp.z * 1000f:F0} mm (rail position {att.AttachedRailPosition:F3}, flipped {att.AttachedRailFlipped}), up {upA:F2} degrees, along {fwdA:F2} degrees; compound {fl.GetComponent<VirtualRigidbody>().IsCompound}; attach events {fl.Attaches}; its grip grabbable while mounted {grabbable}; sound {F45Lights.LastSound}");
                    // switched while mounted (the hand path is H3VR's; here its step), then off the rail: it keeps its state
                    fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f);
                    bool onMounted = fl.IsOn;
                    bool det = false;
                    try { det = att.Detach(); } catch (Exception e) { Log("Detach: " + e.Message); }
                    yield return null; yield return null;
                    Check($"{fl.Def.name}: switched on while mounted, detached, still on (as H3VR keeps it)", onMounted && det && !att.Attached && !fl.GetComponent<VirtualRigidbody>().IsCompound && fl.Detaches == 1 && fl.IsOn,
                          $"on while mounted {onMounted}; Detach {det}, attached {att.Attached}, compound {fl.GetComponent<VirtualRigidbody>().IsCompound}, detach events {fl.Detaches}, on {fl.IsOn}");
                    fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f);     // the hand path only switches a mounted light; the step itself does
                    if (fl.RB != null) fl.RB.isKinematic = true;
                }

            // ---- held in a hand, by the borrowed grab point and pose
            Stage("held in the hand", 60f);
            var hold = lights.FirstOrDefault(x => x != null && x.Grips.Count > 0);
            var hand = Singleton<Player>.I != null ? Singleton<Player>.I.RightInteractionHand : null;
            if (hold != null && hand != null)
            {
                if (hold.RB != null) hold.RB.isKinematic = false;
                bool grabbed = false;
                try { hand.ForceGrab(hold.Inter, hold.Grips[0]); grabbed = true; } catch (Exception e) { Log("ForceGrab: " + e.Message); }
                yield return StartCoroutine(WaitGame(0.5f));
                var gp = hand.grabInfo.grabPoint;
                var pose = F45LightKit.Current != null && F45LightKit.Current.PoseSource != null ? F45LightKit.Current.PoseSource.mainPose : null;
                // 4.3: a light with a built-in pose (or a file) holds with that one, in its group's own asset
                if (PoseFiles.GroupState(hold.Def.id + "_Grip", out var ownPose, out _, out _, out var byFile, out var byBuiltIn, out _) && (byFile || byBuiltIn)) pose = ownPose;
                Check("held in the hand by its grab point with its hand pose (its built-in one, else the game laser's)", grabbed && hand.HoldingInteractable == hold.Inter && gp == hold.Grips[0] && gp.mainPose != null && gp.mainPose == pose,
                      $"holding {(hand.HoldingInteractable != null ? hand.HoldingInteractable.name : "nothing")}, grab point {(gp != null ? gp.name : "none")}, pose {(gp != null && gp.mainPose != null ? gp.mainPose.name : "none")} (expected: {(pose != null ? pose.name : "not loaded")}); {hold.GripNote}");
                // the owner's rule: a light held in the hand switches (B/Y), as the game's lasers; here the switch's step
                int toggles = hold.TogglesDone;
                bool was = hold.IsOn;
                var hh = hold.HoldingHand();
                hold.Step(true, false, 0.05f); hold.Step(false, true, 0.05f);
                Check("held in the hand (not mounted), the hand counts as holding it and a tap switches it", hh == hand && hold.TogglesDone == toggles + 1 && hold.IsOn != was,
                      $"holding hand {(hh == null ? "none" : hh.name)}, switches {hold.TogglesDone - toggles}, on {was} -> {hold.IsOn}");
                // snapped onto the rail while the same hand keeps hold, then off it again: still that hand's light
                if (mount != null)
                {
                    var mt = mount.transform;
                    hold.transform.SetPositionAndRotation(mt.position + mt.up * 0.003f, mt.rotation);
                    if (hold.RB != null) { hold.RB.position = hold.transform.position; hold.RB.rotation = hold.transform.rotation; }
                    Physics.SyncTransforms();
                    bool att = false;
                    try { att = hold.Att.TryAttach(mount); } catch (Exception e) { Log("TryAttach while held: " + e.Message); }
                    yield return null; yield return null; yield return null;
                    var hm = hold.HoldingHand();
                    int t1 = hold.TogglesDone; bool w1 = hold.IsOn;
                    hold.Step(true, false, 0.05f); hold.Step(false, true, 0.05f);
                    Check("snapped onto a rail while held: the same hold counts at once and a tap switches it", att && hold.Att.Attached && hm == hand && hold.TogglesDone == t1 + 1 && hold.IsOn != w1,
                          $"attached {hold.Att.Attached}, holding hand {(hm == null ? "none" : hm.name)}, the hand's grab point {(hand.grabInfo.grabPoint != null ? hand.grabInfo.grabPoint.name : "none")}, switches {hold.TogglesDone - t1}");
                    bool det = false;
                    try { det = hold.Att.Detach(); } catch (Exception e) { Log("Detach while held: " + e.Message); }
                    yield return null; yield return null; yield return null;
                    var hd = hold.HoldingHand();
                    int t2 = hold.TogglesDone; bool w2 = hold.IsOn;
                    hold.Step(true, false, 0.05f); hold.Step(false, true, 0.05f);
                    Check("detached into the hand: still held, a tap switches it", det && !hold.Att.Attached && hd == hand && hold.TogglesDone == t2 + 1 && hold.IsOn != w2,
                          $"detached {det}, holding hand {(hd == null ? "none" : hd.name)}, switches {hold.TogglesDone - t2}");
                    // the rail clicks: the game laser's index click, played by the game's own Attachment as the held light
                    // steps along the rail's slots (here the gun's rail is slid under it)
                    var used = F45LightKit.AudioUsedField?.GetValue(hold.Att) as AudioProfileAttachment;
                    var kit = hold.Kit;
                    var harmony = new HarmonyLib.Harmony("f45.autotest.lights");
                    var play = HarmonyLib.AccessTools.Method(typeof(Attachment), "PlayIndexClickSound");
                    indexClicks = 0;
                    if (play != null) harmony.Patch(play, prefix: new HarmonyLib.HarmonyMethod(typeof(Autotest), nameof(CountIndexClick)));
                    var grb = mount.virtualRigidbody != null ? mount.virtualRigidbody.Rigidbody : null;
                    if (grb != null)
                    {
                        var gunT = grb.transform;
                        var mLocal = Quaternion.Inverse(gunT.rotation) * mt.rotation;
                        var rotGun = hold.transform.rotation * Quaternion.Inverse(mLocal);
                        for (int i = 0; i <= 60; i++)
                        {
                            float along = Mathf.Lerp(-0.04f, 0.04f, i / 60f);
                            var mPos = hold.transform.position - (rotGun * mLocal) * Vector3.forward * along;
                            var gunPos = mPos - rotGun * (Quaternion.Inverse(gunT.rotation) * (mt.position - gunT.position));
                            grb.MoveRotation(rotGun); grb.MovePosition(gunPos);
                            yield return new WaitForFixedUpdate();
                        }
                    }
                    if (play != null) harmony.UnpatchSelf();
                    Check("sliding the held light along a rail plays the game laser's index click", used != null && used == kit.RailAudio && !used.IndexClick.IsNull && used.Attach.IsNull && used.Detach.IsNull && indexClicks > 0,
                          $"profile {(used != null ? used.name : "none")} ({kit.RailAudioState}); index clicks while sliding 8 cm: {indexClicks}; the rail {mount.name}");
                }
                try { hand.ForceDrop(); } catch (Exception) { }
            }
            else Check("held in the hand by its grab point with the game laser's hand pose", false, hold == null ? "no light has a grab point (" + (F45LightKit.Current?.PoseState ?? "no kit") + ")" : "no hand");

            // ---- 4.3 fix: in the player's storage as the game's laser (AutotestLightStorage.cs)
            yield return StartCoroutine(Safe(LightsStorage(lights, gun, mount), "the flashlights in the player's storage"));

            // ---- the wrist menu's Clear Everything removes them, as the game's items
            Stage("Clear Everything", 30f);
            try { Items.ClearUnequippedItems(); } catch (Exception e) { Log("Items.ClearUnequippedItems: " + e.Message); }
            yield return null; yield return null;
            Check("the wrist menu's Clear Everything removes them", lights.All(x => x == null) && F45Lights.Live.Count(x => x != null) == 0, $"{VendoLights.Cleared} removed, {F45Lights.Live.Count(x => x != null)} left");

            // ---- this mod's night level: one spawned there, its beam on the ground
            string storedAtExit = null;
            int exitRemoved = F45LightStorage.ExitRemoved;
            var night = ExternalReference<SceneDef>.Create(Registration.RefIdOf("night")).GetAsset();
            if (night != null)
            {
                Stage("loading Spooky 45 Range", 300f);
                float tn = Time.realtimeSinceStartup;
                FLSceneManager.SceneTransitionAsync(night, night.GameMode != null && night.GameMode.KeepPlayerStateFromHub, true);
                while ((LevelBuilder.Current == null || !(LevelBuilder.Current.Built || LevelBuilder.Current.Failed)) && Time.realtimeSinceStartup - tn < 300f) yield return null;
                var b = LevelBuilder.Current;
                yield return new WaitForSecondsRealtime(3f);
                Check("Spooky 45 Range built", b != null && b.Built, b == null ? "no level" : b.Failure ?? $"{Time.realtimeSinceStartup - tn:F0} s");
                if (b != null && b.Built)
                {
                    // the trees' colors stay off their meshes: only the ground (vertex-tinted materials) has a color channel
                    int colored = 0, wrong = 0; string firstWrong = null;
                    foreach (var mr in b.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var mf = mr.GetComponent<MeshFilter>();
                        var mesh = mf != null ? mf.sharedMesh : null;
                        if (mesh == null || !mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) continue;
                        colored++;
                        if (!mr.sharedMaterials.Any(x => x != null && x.HasProperty("_VertexColorStrength") && x.GetFloat("_VertexColorStrength") > 0f)) { wrong++; firstWrong = firstWrong ?? mr.name; }
                    }
                    Check("the trees' meshes have no color channel (the wind mask stays in the cache)", wrong == 0, $"{colored} renderers with vertex colors, {wrong} of them without a vertex-tinted material{(firstWrong != null ? " (first: " + firstWrong + ")" : "")}");
                    // 4.3: the tree wind was taken out again: the trees are plain models, as in 4.2, with no skinning (the level's own
                    // meshes are named "F45 ...")
                    int skinned = b.GetComponentsInChildren<SkinnedMeshRenderer>(true).Count(x => x.sharedMesh != null && x.sharedMesh.name.StartsWith("F45 "));
                    Check("the trees are plain models (no SkinnedMeshRenderer among the level's renderers)", skinned == 0, $"{skinned} skinned renderers with the level's own meshes (pass 0), Shadow Quality {F45Graphics.CfgShadow.Value}");
                    Stage("a light in Spooky 45 Range", 120f);
                    var d = doc.lights[0];
                    var h2 = Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
                    var f = h2 != null ? Flat(h2.forward) : Vector3.forward;
                    // away from the Vendo's lamp: 6 m behind the player, pointing 30 degrees down at the ground 3 m beyond
                    var place = (h2 != null ? h2.position : Vector3.up) - f * 6f;
                    var aim = Quaternion.LookRotation(Quaternion.AngleAxis(30f, Vector3.Cross(Vector3.up, -f)) * -f, Vector3.up);
                    GameObject made = null; bool done = false;
                    SpawnInto(VendoLights.Defs[d.id], place, g => { made = g; done = true; });
                    float tw = Time.realtimeSinceStartup;
                    while (!done && Time.realtimeSinceStartup - tw < 60f) yield return null;
                    var fl = made != null ? made.GetComponent<F45Light>() : null;
                    if (fl != null)
                    {
                        if (fl.RB != null) fl.RB.isKinematic = true;
                        fl.transform.SetPositionAndRotation(place, aim);
                        var lt = fl.Light.transform;
                        RaycastHit hit;
                        bool ground = Physics.Raycast(lt.position, lt.forward, out hit, 30f, ~0, QueryTriggerInteraction.Ignore);
                        var center = ground ? hit.point : place + aim * Vector3.forward * 3f;
                        var pts = new List<Vector3>();
                        for (int i = 0; i < 9; i++) pts.Add(center + new Vector3((i % 3 - 1) * 0.15f, 0.01f, (i / 3 - 1) * 0.15f));
                        var from = place + Vector3.up * 0.6f - aim * Vector3.forward * 0.8f;
                        readings = new List<(string, List<Vector3>)> { ("beam", pts) };
                        yield return StartCoroutine(Picture(b, "flashlight_off", from, center, 60f));
                        lastReadings.TryGetValue("beam", out var off);
                        fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f);
                        yield return null;
                        yield return StartCoroutine(Picture(b, "flashlight_on", from, center, 60f));
                        lastReadings.TryGetValue("beam", out var onv);
                        readings = null;
                        // the head of the switched-on light from 0.4 m in front of it and a little above: no saturated white ball
                        var lens = fl.Light.transform.position;
                        var eye = lens + fl.Light.transform.forward * 0.4f + Vector3.up * 0.12f + Vector3.Cross(Vector3.up, fl.Light.transform.forward).normalized * 0.12f;
                        yield return StartCoroutine(Picture(b, "flashlight_head", eye, lens, 40f));
                        int sat = 0, win = 0;
                        if (lastPixels != null)
                        {
                            var c4 = lastVP * new Vector4(lens.x, lens.y, lens.z, 1f);
                            int cx = (int)((c4.x / c4.w * 0.5f + 0.5f) * lastW), cy = (int)((c4.y / c4.w * 0.5f + 0.5f) * lastH);
                            for (int yy = cy - 60; yy <= cy + 60; yy++)
                                for (int xx = cx - 60; xx <= cx + 60; xx++)
                                {
                                    if (xx < 0 || yy < 0 || xx >= lastW || yy >= lastH) continue;
                                    var q = lastPixels[yy * lastW + xx]; win++;
                                    if (q.r >= 250 && q.g >= 250 && q.b >= 250) sat++;
                                }
                        }
                        Check("the switched-on light's head shows no full-bright white ball", win > 0 && sat < win * 0.01f,
                              $"{sat} of {win} pixels pure white around the head (pass: under 1 %); picture F45_night_flashlight_head");
                        Check("in Spooky 45 Range it spawns and its beam lights the ground", fl.IsOn && F45LightKit.Current != null && F45LightKit.Current.gameObject.scene == b.gameObject.scene && ground && onv >= 0 && onv - off >= 4.0,
                              $"on {fl.IsOn}; the beam meets {(ground ? hit.collider.name + $" {hit.distance:F1} m away" : "nothing within 30 m")}; ground in the beam {off:F1} -> {onv:F1} /255 (pass: 4 or more brighter); pictures F45_night_flashlight_off/_on");
                        // 4.3 fix: left in one of the player's pockets when the level is left (checked in the Hub)
                        var sling = Singleton<Player>.I != null ? Singleton<Player>.I.pockets.rifleSling : null;
                        if (fl.Storable != null && sling != null && !sling.Occupied && sling.CanStore(fl.Storable))
                        {
                            if (fl.RB != null) fl.RB.isKinematic = false;
                            try { sling.Store(fl.Storable, false, false, true); } catch (Exception e) { Log("Store before leaving: " + e.Message); }
                            yield return null;
                            storedAtExit = fl.Storable.IsInStorage ? $"{fl.Def.name} in {sling.name}, shining {fl.IsOn}" : null;
                        }
                        Log("stored when the level is left: " + (storedAtExit ?? "nothing (no pocket took it)"));
                    }
                    else Check("in Spooky 45 Range it spawns and its beam lights the ground", false, "no light spawned (" + VendoLights.LastError + ")");
                }
            }
            var kitCreated = new List<UnityEngine.Object>(F45LightKit.Current != null ? F45LightKit.Current.Created : new List<UnityEngine.Object>());

            Stage("returning to the Hub", 300f);
            float tr = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(CommonSceneDefs.Hub, keepPlayerState: false, keepPlayerHealth: false);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && InHub()) && Time.realtimeSinceStartup - tr < 300f) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(4f);
            Check("back in the Hub", InHub(), $"{Time.realtimeSinceStartup - tr:F0} s");
            var left = FindObjectsByType<F45Light>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var kits = FindObjectsByType<F45LightKit>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            int alive = kitCreated.Count(o => o != null);
            Check("nothing of the flashlights left after the scene change", left.Length == 0 && kits.Length == 0 && F45LightKit.Current == null && alive == 0 && F45Lights.Live.Count(x => x != null) == 0,
                  $"{left.Length} lights, {kits.Length} kits, {alive} of {kitCreated.Count} created assets alive");
            {
                var p = Singleton<Player>.I;
                var sling = p != null ? p.pockets.rifleSling : null;
                var proxy = sling != null ? ProxyField?.GetValue(sling) as GameObject : null;
                Check("a light stored when the level is left is removed as the game fades out, the pocket empty, no picture left", storedAtExit != null && F45LightStorage.ExitRemoved > exitRemoved && sling != null && !sling.Occupied && proxy == null && left.Length == 0,
                      $"stored before leaving: {storedAtExit ?? "nothing"}; removed as the level was left: {F45LightStorage.ExitRemoved - exitRemoved}; in the Hub the pocket {(sling == null ? "missing" : sling.Occupied ? "holds " + (sling.GetMainStored() != null ? sling.GetMainStored().name : "a lost object") : "is empty")}, picture {(proxy == null ? "none" : proxy.name)}");
            }
            Check("still listed in the Vendo", VendoLights.Defs.Values.All(d => ItemDb.GetAllItems().Contains(d)), $"{ItemDb.GetAllItems().Count} items");
            Summary();
            finished = true;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }
    }
}

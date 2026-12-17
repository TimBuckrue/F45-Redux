// 4.3 self-test of the flashlights in the player's storage (src/LightStorage.cs), a stage of `-f45-autotest lights` in
// the game's own Indoor Range (AutotestLights.cs). The game's Laser_Nstar is spawned as the control. For each of the six
// lights: a Storable whose definition is the laser's (pockets, pocket size, grid size, harness, view axis, the grip it is
// taken out by) with no spawn lock, and its pocket picture origin from its own bounds; switched on, held, let go, and
// stored in one of the player's pockets: found there, dark, its picture without the beam's cone and placed as the laser's;
// a save of the player, of the light alone, and of the scene while it is stored holding no object of this mod; taken out by
// the hand by its grip and shining again. A quick belt slot (a belt of the game's put on the player) and a storage grid
// (one in the level, else a backpack of the game's) are tried when the content has one, and logged when it has not. On
// the M4A1's rail: the gun's storage reads the light without an error and answers as with the game's laser on it, and the
// gun holstered with the light on it and taken out again. Waits are in game time with real-time limits.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Footlong;
using Footlong.Content;
using Footlong.Serialization;
using UnityEngine;

namespace F45Redux
{
    public partial class Autotest
    {
        static readonly FieldInfo ProxyField = HarmonyLib.AccessTools.Field(typeof(Pocket), "proxyRenderer");
        /// <summary>what a save names of this mod: any text with its content module in it</summary>
        const string ModMark = Registration.Module;

        IEnumerator LightsStorage(List<F45Light> lights, GameObject gun, AttachmentMount mount)
        {
            Stage("the flashlights in the player's storage", StorageStageLimit);
            var player = Singleton<Player>.I;
            var hand = player != null ? player.RightInteractionHand : null;
            var head = player != null ? player.Head : null;
            var front = head != null ? head.position + Flat(head.forward) * 0.6f : Vector3.up;

            // ---- the control: the game's own laser
            var laserDef = ExternalReference<ItemDef>.Create(F45Lights.PoseItem).GetAsset();
            GameObject laser = null; bool got = false;
            if (laserDef != null) SpawnInto(laserDef, front + Vector3.up * 0.2f, g => { laser = g; got = true; });
            float t0 = Time.realtimeSinceStartup;
            while (laserDef != null && !got && Time.realtimeSinceStartup - t0 < 30f) yield return null;
            var ls = laser != null ? laser.GetComponent<Storable>() : null;
            var lthr = laser != null ? laser.GetComponent<Throwable>() : null;
            var linter = laser != null ? laser.GetComponent<Interactable>() : null;
            if (laser != null && laser.GetComponent<Rigidbody>() != null) laser.GetComponent<Rigidbody>().isKinematic = true;
            Check("control: the game's laser is storable, with a storage definition", ls != null && ls.Def != null && ls.Def.Item != null && lthr != null && linter != null,
                  ls == null ? "no Storable (" + (laserDef == null ? "Laser_Nstar is not in the content system" : "no laser spawned") + ")" : Describe(ls) + "; " + F45LightStorage.State);
            if (ls == null || ls.Def == null || hand == null || lights.Count == 0)
            {
                if (laser != null) Destroy(laser);
                yield break;
            }
            var kit = F45LightKit.Current;
            Check("control: the laser's pocket picture origin read from its prefab is the spawned laser's", kit != null && kit.HasPocketOrigin && ls.PocketOrigin != null &&
                  (ls.PocketOrigin.localPosition - LaserOriginInRoot(laser, kit).position).magnitude < 1e-4f && Quaternion.Angle(ls.PocketOrigin.localRotation, LaserOriginInRoot(laser, kit).rotation) < 0.1f,
                  $"spawned {Origin(ls)}; read in the rail's frame {(kit != null && kit.HasPocketOrigin ? $"{F45Lights.Fmt(kit.PocketInMount.position)} turned {F45Lights.Fmt(kit.PocketInMount.rotation.eulerAngles)}" : "not read")}");

            // ---- one of the player's own pockets that takes the laser, the laser stored and taken out as the control
            var pockets = new List<Pocket>();
            try { pockets = player.pockets.AllPockets().Where(p => p != null).ToList(); } catch (Exception e) { Log("the player's pockets: " + e.Message); }
            var pocket = pockets.FirstOrDefault(p => !p.virtualPocket && p.isActiveAndEnabled && !p.Occupied && p.CanStore(ls));
            Log("the player's pockets: " + string.Join(", ", pockets.Select(p => $"{p.name} ({p.tag}) {p.size}{(p.Occupied ? " full" : "")}{(p.isActiveAndEnabled ? "" : " off")}, takes the laser {p.CanStore(ls)}").ToArray()));
            // the laser's picture in a pocket, as the control for the lights' (shown: the pocket draws one that can be seen; the
            // rifle sling does not: Pocket.CreateProxyRenderer gives a pocket with showContents off and no scaleToFitInPocket
            // the target scale 0, so its picture shrinks to nothing)
            var laserPics = new Dictionary<Pocket, Pic>();
            // the laser's beam and rail-up in its own frame, to compare which way pictures point
            var lline = laser.GetComponentInChildren<LineRenderer>(true);
            var lap = laser.GetComponent<Attachment>()?.AttachPoints;
            var laserBeam = lline != null ? Quaternion.Inverse(laser.transform.rotation) * lline.transform.forward : Vector3.forward;
            var laserUp = lap != null && lap.Length > 0 ? lap[0].Point.localRotation * Vector3.up : Vector3.up;
            Quaternion laserStoredAs = Quaternion.identity;      // the laser's pocket origin in the world as it was stored in the belt
            GrabPoint laserOut = null;
            if (pocket != null)
            {
                Pic lp = null;
                yield return StartCoroutine(Safe(LaserInPocket(pocket, ls, laserBeam, laserUp, hand, x => lp = x), "the laser in " + pocket.name));
                laserPics[pocket] = lp;
                laserOut = hand.HoldingInteractable == linter ? hand.grabInfo.grabPoint : null;
                try { hand.ForceDrop(); } catch (Exception) { }
                if (laser.GetComponent<Rigidbody>() != null) laser.GetComponent<Rigidbody>().isKinematic = true;
                laser.transform.position = front + Vector3.up * 0.2f;
            }

            // ---- a quick belt slot: the player's own belt, else a belt of the game's with pockets put on the player
            GameObject belt = null; Pocket beltPocket = null; string beltName = null;
            yield return StartCoroutine(Safe(WearBelt(player, ls, g => belt = g, p => beltPocket = p, n => beltName = n), "finding a quick belt slot"));
            if (beltPocket != null)
            {
                Pic lp = null;
                laserStoredAs = laser.transform.rotation * ls.PocketOrigin.localRotation;
                yield return StartCoroutine(Safe(LaserInPocket(beltPocket, ls, laserBeam, laserUp, hand, x => lp = x), "the laser in " + beltPocket.name));
                laserPics[beltPocket] = lp;
                try { hand.ForceDrop(); } catch (Exception) { }
                if (laser.GetComponent<Rigidbody>() != null) laser.GetComponent<Rigidbody>().isKinematic = true;
                laser.transform.position = front + Vector3.up * 0.2f;
            }
            // ---- a storage grid: one of the level's, else a backpack of the game's lying in front of the player
            GameObject pack = null; GridStorage grid = null;
            yield return StartCoroutine(Safe(FindGrid(ls, front, g => pack = g, g => grid = g), "finding a storage grid"));

            // ---- the gun with the game's laser on its rail, as the control for the lights on it
            string laserOnGun = null;
            var latt = laser.GetComponent<Attachment>();
            if (mount != null && latt != null && latt.AttachPoints != null && latt.AttachPoints.Length > 0)
            {
                var mt = mount.transform;
                var ap = latt.AttachPoints[0].Point;
                var rot = mt.rotation * Quaternion.Inverse(ap.localRotation);
                var lrb = laser.GetComponent<Rigidbody>();
                if (lrb != null) lrb.isKinematic = false;
                laser.transform.SetPositionAndRotation(mt.position + mt.up * 0.003f - rot * ap.localPosition, rot);
                if (lrb != null) { lrb.position = laser.transform.position; lrb.rotation = rot; }
                Physics.SyncTransforms();
                bool on = false;
                try { on = latt.TryAttach(mount); } catch (Exception e) { Log("TryAttach (laser): " + e.Message); }
                yield return null; yield return null;
                var lv = laser.GetComponent<VirtualRigidbody>();
                var lcs = on && lv != null && lv.IsCompound ? lv.parent.storable : null;
                try { if (lcs != null) laserOnGun = Answers(lcs); } catch (Exception e) { Log("the gun with the laser: " + e.Message); }
                Log($"the gun with the game's laser on {mount.name}: {(laserOnGun ?? $"attached {on}, no answers")}");
                try { if (latt.Attached) latt.Detach(); } catch (Exception e) { Log("Detach (laser): " + e.Message); }
                yield return null; yield return null;
                if (lrb != null) lrb.isKinematic = true;
                laser.transform.position = front + Vector3.up * 0.2f;
            }

            // the light the hand stage held was let go while it hovered the rail it slid along, and the game's attachment
            // mounts a held attachment let go over a rail (Attachment.Interactable_OnDrop): taken off before the storage checks,
            // and moved away from the rail, or the next grab and drop there mounts it again (the second run's Tactical Flashlight)
            int park = 0;
            foreach (var fl in lights)
                if (fl != null && fl.Att != null && fl.Att.Attached)
                {
                    Log($"{fl.Def.name} is on {(fl.Att.AttachedMount != null ? fl.Att.AttachedMount.name : "a mount")} when the storage checks begin (let go over a rail in the hand stage): taken off and moved away from the rail");
                    try { fl.Att.Detach(false); } catch (Exception e) { Log("Detach: " + e.Message); }
                    yield return null; yield return null;
                    Park(fl, front, park++);
                    yield return StartCoroutine(WaitGame(0.3f));
                }
            // ---- the player's way with a mounted light: grabbed on the rail by its grip, taken off by the hand, carried away
            // from the rail, let go over a pocket. The light alone is stored, the gun stays out
            // (each part runs through Safe: an error ends that part with a failed check, never the stage)
            yield return StartCoroutine(Safe(Sequence(), "the mounted light taken off and stored"));
            foreach (var light in lights)
                if (light != null) yield return StartCoroutine(Safe(OneLight(light), light.Def.name + ": its storage checks"));

            // put back: the belt off the player, the backpack and the laser gone
            if (belt != null)
            {
                var bs = belt.GetComponent<Storable>();
                try { if (bs != null && bs.IsInStorage) bs.inStorage.Remove(bs); } catch (Exception e) { Log("taking the belt off: " + e.Message); }
                Destroy(belt);
            }
            if (pack != null) Destroy(pack);
            if (laser != null) Destroy(laser);
            yield return null; yield return null;

            IEnumerator Sequence()
            {
                var first = lights.FirstOrDefault(x => x != null && x.Storable != null && x.Grips.Count > 0 && x.Att != null);
                if (first == null || mount == null || pocket == null || gun == null) { Log("the player's way with a mounted light not tried: " + (first == null ? "no light with a grip" : mount == null ? "no rail" : pocket == null ? "no pocket" : "no gun")); yield break; }
            {
                var att = first.Att; var mt = mount.transform; var s = first.Storable; var grip = first.Grips[0];
                if (first.RB != null) first.RB.isKinematic = false;
                first.transform.SetPositionAndRotation(mt.position + mt.up * 0.003f, mt.rotation);
                if (first.RB != null) { first.RB.position = first.transform.position; first.RB.rotation = first.transform.rotation; }
                Physics.SyncTransforms();
                bool on = false;
                try { on = att.TryAttach(mount); } catch (Exception e) { Log("TryAttach: " + e.Message); }
                yield return null; yield return null;
                try { hand.ForceGrab(first.Inter, grip); } catch (Exception e) { Log("ForceGrab (mounted): " + e.Message); }
                yield return StartCoroutine(WaitGame(0.3f));
                bool heldMounted = att.Attached && hand.grabInfo.grabPoint == grip;
                bool off = false;
                try { off = att.Detach(); } catch (Exception e) { Log("Detach (held): " + e.Message); }
                yield return StartCoroutine(WaitGame(0.3f));
                bool heldLoose = off && !att.Attached && hand.HoldingInteractable == first.Inter;
                // carried away: the rail is moved 2 m off, so the light no longer hovers it when it is let go
                // (the gun's Rigidbody is made again after a detach: the one read before the light was mounted is gone)
                var gunAt = gun.transform.position;
                MoveGun(gun, gunAt + Vector3.up * 2f);
                yield return StartCoroutine(WaitGame(0.3f));
                try { hand.ForceDrop(); } catch (Exception) { }
                yield return null;
                bool loose = !att.Attached && !first.GetComponent<VirtualRigidbody>().IsCompound;
                bool can = pocket.CanStore(s);
                try { if (can) pocket.Store(s, true, false, true); } catch (Exception e) { Log("Store (taken off): " + e.Message); }
                yield return StartCoroutine(WaitGame(0.5f));
                bool stored = s.IsInStorage && pocket.GetMainStored() == s && !first.gameObject.activeInHierarchy && gun.activeInHierarchy;
                SavedPlayerState saved = null; CompoundObjectState alone = null;
                try { saved = player.SaveState(false); } catch (Exception e) { Log("Player.SaveState (taken off): " + e.Message); }
                try { alone = ObjectSerialization.SaveObjectState(first.gameObject); } catch (Exception e) { Log("SaveObjectState (taken off): " + e.Message); }
                var entry = saved?.Pockets?.FirstOrDefault(p => p != null && p.tag == pocket.tag);
                try { pocket.GrabbedPocket(hand); } catch (Exception e) { Log("GrabbedPocket (taken off): " + e.Message); }
                yield return StartCoroutine(WaitGame(0.3f));
                bool outOk = !s.IsInStorage && hand.HoldingInteractable == first.Inter && hand.grabInfo.grabPoint == grip;
                Check($"{first.Def.name}: mounted, taken off the rail by the hand, carried off, and let go over {pocket.name}: the light alone is stored and saved as nothing, the gun stays out, taken out by its grip",
                      on && heldMounted && heldLoose && loose && can && stored && saved != null && entry != null && (entry.state == null || entry.state.contents == null) && alone == null && outOk,
                      $"mounted {on}, held on the rail by {(heldMounted ? grip.name : "something else")}, taken off into the hand {heldLoose}, let go loose {loose}, CanStore {can}, stored alone {stored} " +
                      $"(the pocket holds {(pocket.GetMainStored() != null ? pocket.GetMainStored().name : "nothing")}), the pocket's save {(entry == null ? "missing" : entry.state?.contents == null ? "empty" : "has contents")}, " +
                      $"the light alone {(alone == null ? "nothing" : "saved")}; taken out {outOk}, the hand holds {(hand.HoldingInteractable != null ? hand.HoldingInteractable.name : "nothing")} by {(hand.grabInfo.grabPoint != null ? hand.grabInfo.grabPoint.name : "no grip")}");
                try { hand.ForceDrop(); } catch (Exception) { }
                yield return null;
                if (first.Att.Attached) try { first.Att.Detach(false); } catch (Exception) { }
                yield return null;
                Park(first, front, 0);
                MoveGun(gun, gunAt);
                yield return StartCoroutine(WaitGame(0.3f));
            }
            }

            IEnumerator OneLight(F45Light fl)
            {
                if (fl == null) yield break;
                string name = fl.Def.name;
                // each light's checks start from a loose light: not attached, not part of any gun's compound body
                {
                    var v = fl.GetComponent<VirtualRigidbody>();
                    bool attached = fl.Att != null && fl.Att.Attached, compound = v != null && v.IsCompound;
                    if (attached || compound)
                    {
                        Check($"{name}: loose before its storage checks (not attached, not part of a gun)", false,
                              $"attached {attached}{(attached && fl.Att.AttachedMount != null ? " to " + fl.Att.AttachedMount.name : "")}, part of a compound body {compound}: its storage checks are skipped");
                        yield break;
                    }
                    Log($"{name}: loose before its storage checks (not attached, not part of a gun)");
                }
                var s = fl.Storable;
                var thr = fl.GetComponent<Throwable>();
                var inter = fl.Inter;
                var grip = fl.Grips.FirstOrDefault();
                // its definition, as the laser's
                bool same = s != null && s.Def != null && s.GetAllowPocket() == ls.GetAllowPocket() && s.GetPocketSize() == ls.GetPocketSize() && s.GetGridSize() == ls.GetGridSize() &&
                            s.Def.AllowHarness == ls.Def.AllowHarness && s.Def.ForceFaceForwardInGrid == ls.Def.ForceFaceForwardInGrid && s.GetGridFlatAxis() == ls.GetGridFlatAxis() &&
                            (thr.preferredGrabPoint != null) == (lthr.preferredGrabPoint != null);
                var ob = F45LightStorage.Bounds(fl.Def);
                bool originOk = s != null && kit != null && kit.HasPocketOrigin && Quaternion.Angle(s.PocketOrigin.localRotation, kit.PocketInMount.rotation) < 0.1f &&
                                new Bounds(ob.center, ob.size + Vector3.one * 0.02f).Contains(s.PocketOrigin.localPosition);
                Check($"{name}: storable as the game's laser (pockets, pocket size, grid, harness, view axis, the grip out), no spawn lock, not a saved object, its pocket origin from its own bounds",
                      same && !s.CanSpawnLock() && s.Def.Item != null && fl.GetComponentInChildren<SerializableObjectRoot>(true) == null && originOk &&
                      fl.Parts != null && fl.Parts.GetComponent<HideInProxyRenderer>() != null,
                      s == null ? "no Storable (" + fl.StorageNote + ")" : $"ours {Describe(s)}, spawn lock {s.CanSpawnLock()}; the laser's {Describe(ls)}; origin {fl.PocketNote}, bounds {F45Lights.Fmt(ob.min)} to {F45Lights.Fmt(ob.max)}");
                if (s == null || s.Def == null) yield break;

                // ---- switched on, held, let go, and stored in the pocket
                if (pocket != null)
                {
                    if (fl.RB != null) fl.RB.isKinematic = false;
                    if (!fl.IsOn) fl.ToggleSavedSettingActive();
                    int setting = fl.SettingsIndex;
                    try { hand.ForceGrab(inter, grip); } catch (Exception e) { Log("ForceGrab: " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.3f));
                    bool held = hand.HoldingInteractable == inter;
                    try { hand.ForceDrop(); } catch (Exception) { }
                    // as the hand stores on letting go over a pocket (InteractionHand: CanStore, then Store with the player's input)
                    bool can = pocket.CanStore(s);
                    try { if (can) pocket.Store(s, true, false, true); } catch (Exception e) { Log("Store: " + e.Message); }
                    yield return StartCoroutine(WaitGame(1f));
                    bool picOk = PictureAsLaser(pocket, fl, laserPics, out string pnote);
                    Check($"{name}: switched on, held, let go, and stored in {pocket.name}: found there, dark, its picture without the beam and placed as the laser's",
                          held && can && s.IsInStorage && ReferenceEquals(s.inStorage, pocket) && pocket.GetMainStored() == s && !fl.gameObject.activeInHierarchy && !fl.IsOn &&
                          fl.SettingsIndex == setting && picOk,
                          $"held {held}, CanStore {can}, in storage {s.IsInStorage}, the pocket holds {(pocket.GetMainStored() != null ? pocket.GetMainStored().name : "nothing")}, " +
                          $"active {fl.gameObject.activeInHierarchy}, shining {fl.IsOn}, setting {fl.SettingsIndex}; {pnote}");

                    // saves while it is stored
                    SavedPlayerState saved = null; CompoundObjectState alone = null; SavedSceneState scene = null;
                    try { saved = player.SaveState(false); } catch (Exception e) { Log("Player.SaveState: " + e.Message); }
                    try { alone = ObjectSerialization.SaveObjectState(fl.gameObject); } catch (Exception e) { Log("SaveObjectState: " + e.Message); }
                    try { scene = ObjectSerialization.SaveSceneState(); } catch (Exception e) { Log("SaveSceneState: " + e.Message); }
                    var entry = saved?.Pockets?.FirstOrDefault(p => p != null && p.tag == pocket.tag);
                    var named = Named(saved).Concat(Named(scene)).Distinct().ToList();
                    Check($"{name}: a save while it is stored holds no object of this mod (the pocket saved as empty, the light alone as nothing, the scene's save)",
                          saved != null && scene != null && entry != null && (entry.state == null || entry.state.contents == null) && alone == null && named.Count == 0,
                          saved == null ? "no save" : $"pocket entry {(entry == null ? "missing" : entry.state == null ? "no state" : entry.state.contents == null ? "empty" : "has contents")}, the light alone {(alone == null ? "nothing" : "saved")}, " +
                          $"the scene's {(scene == null ? "not made" : scene.ObjectsInScene.Count + " objects")}; {(named.Count == 0 ? "no object of " + ModMark : string.Join(", ", named.Take(5).ToArray()))}");

                    // taken out again by the hand
                    try { pocket.GrabbedPocket(hand); } catch (Exception e) { Log("GrabbedPocket: " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.3f));
                    Check($"{name}: taken out of the pocket by the hand, by its grip as the laser by its own, shining again",
                          !s.IsInStorage && !pocket.Occupied && fl.gameObject.activeInHierarchy && hand.HoldingInteractable == inter && hand.grabInfo.grabPoint == grip && grip != null &&
                          fl.IsOn && fl.SettingsIndex == setting && ProxyField?.GetValue(pocket) as GameObject == null,
                          $"in storage {s.IsInStorage}, the pocket {(pocket.Occupied ? "full" : "empty")}, active {fl.gameObject.activeInHierarchy}, the hand holds {(hand.HoldingInteractable != null ? hand.HoldingInteractable.name : "nothing")} " +
                          $"by {(hand.grabInfo.grabPoint != null ? hand.grabInfo.grabPoint.name : "no grip")} (the laser by {(laserOut != null ? laserOut.name : "no grip")}), shining {fl.IsOn}");
                    try { hand.ForceDrop(); } catch (Exception) { }
                    yield return null;
                }
                else Check($"{name}: stored in a pocket of the player's", false, "no pocket of the player's takes the laser");

                // ---- a quick belt slot
                if (beltPocket != null)
                {
                    // turned as the laser was when it was stored there: the pocket fits a picture by the cardinal turn closest
                    // to how the item came in (IStorage.FitIntoBox), so the same way in must give the same picture
                    if (fl.RB != null) fl.RB.isKinematic = true;
                    var turn = laserStoredAs * Quaternion.Inverse(s.PocketOrigin.localRotation);
                    fl.transform.rotation = turn;
                    if (fl.RB != null) fl.RB.rotation = turn;
                    Physics.SyncTransforms();
                    bool can = beltPocket.CanStore(s);
                    try { if (can) beltPocket.Store(s, true, false, true); } catch (Exception e) { Log("Store (belt): " + e.Message); }
                    yield return StartCoroutine(WaitGame(1f));
                    bool found = s.IsInStorage && beltPocket.GetMainStored() == s && !fl.gameObject.activeInHierarchy;
                    bool bpic = PictureAsLaser(beltPocket, fl, laserPics, out string bnote);
                    SavedPlayerState saved = null;
                    try { saved = player.SaveState(false); } catch (Exception e) { Log("Player.SaveState (belt): " + e.Message); }
                    var named = Named(saved);
                    try { beltPocket.GrabbedPocket(hand); } catch (Exception e) { Log("GrabbedPocket (belt): " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.3f));
                    bool outOk = !s.IsInStorage && fl.gameObject.activeInHierarchy && hand.HoldingInteractable == inter;
                    Check($"{name}: stored in the quick belt slot {beltPocket.name} of {beltName}, found there, its picture without the beam and placed as the laser's, a save holds no object of this mod, taken out by the hand",
                          can && found && bpic && saved != null && named.Count == 0 && outOk,
                          $"CanStore {can}, found {found}, {bnote}, save {(saved == null ? "not made" : named.Count == 0 ? "clean" : string.Join(", ", named.Take(5).ToArray()))}, taken out {outOk} by {(hand.grabInfo.grabPoint != null ? hand.grabInfo.grabPoint.name : "no grip")}");
                    try { hand.ForceDrop(); } catch (Exception) { }
                    yield return null;
                }

                // ---- a storage grid
                if (grid != null)
                {
                    bool can = grid.CanStore(s, true);
                    try { if (can) grid.Store(s, false, true, true); } catch (Exception e) { Log("GridStorage.Store: " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.5f));
                    bool inGrid = s.IsInStorage && ReferenceEquals(s.inStorage, grid) && !fl.gameObject.activeInHierarchy;
                    GridStorage.SavedState gs = null;
                    try { gs = grid.SaveState(); } catch (Exception e) { Log("GridStorage.SaveState: " + e.Message); }
                    var named = Named(gs);
                    try { if (s.IsInStorage) s.inStorage.Remove(s); } catch (Exception e) { Log("GridStorage.Remove: " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.3f));
                    Check($"{name}: stored in the storage grid {grid.name}, saved with no contents and no object of this mod, taken out",
                          can && inGrid && gs != null && gs.items != null && gs.items.All(x => x == null || x.contents == null) && named.Count == 0 && !s.IsInStorage && fl.gameObject.activeInHierarchy,
                          $"CanStore {can}, in the grid {inGrid}, saved {(gs?.items == null ? "nothing" : gs.items.Count + " cell(s), " + gs.items.Count(x => x != null && x.contents != null) + " with contents")}, names {named.Count}, taken out {!s.IsInStorage}");
                }

                // ---- on the gun's rail: the gun's storage reads it; the gun holstered with it on and taken out
                if (mount != null && fl.Att != null)
                {
                    var att = fl.Att;
                    var mt = mount.transform;
                    if (fl.RB != null) fl.RB.isKinematic = false;
                    fl.transform.SetPositionAndRotation(mt.position + mt.up * 0.003f, mt.rotation);
                    if (fl.RB != null) { fl.RB.position = fl.transform.position; fl.RB.rotation = fl.transform.rotation; }
                    Physics.SyncTransforms();
                    bool on = false;
                    try { on = att.TryAttach(mount); } catch (Exception e) { Log("TryAttach: " + e.Message); }
                    yield return null; yield return null;
                    var vrb = fl.GetComponent<VirtualRigidbody>();
                    var cs = on && vrb != null && vrb.IsCompound ? vrb.parent.storable : null;
                    string answers = null, failed = null;
                    try { if (cs != null) answers = Answers(cs); } catch (Exception e) { failed = e.GetType().Name + ": " + e.Message; }
                    Check($"{name}: on {mount.name}, the gun's storage reads the light without an error and answers as with the game's laser on it",
                          on && cs != null && failed == null && (laserOnGun == null || answers == laserOnGun),
                          failed ?? (cs == null ? $"attached {on}, no storage of the gun" : $"with the light: {answers}; with the laser: {laserOnGun ?? "not measured"}"));
                    if (cs != null && pocket != null)
                    {
                        if (!fl.IsOn) fl.ToggleSavedSettingActive();
                        bool can = pocket.CanStore(cs);
                        try { if (can) pocket.Store(cs, true, false, true); } catch (Exception e) { Log("Store (the gun): " + e.Message); }
                        yield return StartCoroutine(WaitGame(0.5f));
                        bool stored = cs.IsInStorage && !fl.gameObject.activeInHierarchy && !fl.IsOn;
                        SavedPlayerState saved = null;
                        try { saved = player.SaveState(false); } catch (Exception e) { Log("Player.SaveState (the gun): " + e.Message); }
                        var entry = saved?.Pockets?.FirstOrDefault(p => p != null && p.tag == pocket.tag);
                        var named = Named(saved);
                        try { pocket.GrabbedPocket(hand); } catch (Exception e) { Log("GrabbedPocket (the gun): " + e.Message); }
                        yield return StartCoroutine(WaitGame(0.3f));
                        var hi = hand.HoldingInteractable;
                        bool back = !cs.IsInStorage && att.Attached && att.AttachedMount == mount && fl.gameObject.activeInHierarchy && fl.IsOn && hi != null && hi == vrb.parent.interactable;
                        Check($"{name}: the gun holstered with it on, dark while holstered, saved with the gun and no object of this mod, taken out with the light on it shining",
                              can && stored && saved != null && entry != null && entry.state != null && entry.state.contents != null && named.Count == 0 && back,
                              $"CanStore {can}, holstered {stored}, the pocket's save {(entry == null ? "missing" : entry.state?.contents == null ? "empty" : "the gun")}, names {named.Count}, " +
                              $"taken out {!cs.IsInStorage}, still attached {att.Attached}, shining {fl.IsOn}, the hand holds {(hi != null ? hi.name : "nothing")}");
                        try { hand.ForceDrop(); } catch (Exception) { }
                        yield return null;
                        fl.ToggleSavedSettingActive();
                    }
                    try { if (att.Attached) att.Detach(); } catch (Exception e) { Log("Detach: " + e.Message); }
                    yield return null; yield return null;
                    MoveGun(gun, gun.transform.position);      // its body as it is now, held still
                }
                if (fl.IsOn) fl.ToggleSavedSettingActive();
                Park(fl, front, lights.IndexOf(fl));      // off the rail, so no later drop near it mounts it
            }
        }

        /// <summary>the laser's pocket origin as the kit read it, back in the spawned laser's root frame</summary>
        static Pose LaserOriginInRoot(GameObject laser, F45LightKit kit)
        {
            var att = laser.GetComponent<Attachment>();
            var ap = att != null && att.AttachPoints != null && att.AttachPoints.Length > 0 ? att.AttachPoints[0].Point : new LocalPoint();
            return new Pose(ap.localPosition + ap.localRotation * kit.PocketInMount.position, ap.localRotation * kit.PocketInMount.rotation);
        }

        /// <summary>a belt of the game's with pockets put on the player, and one of its pockets that takes the laser</summary>
        IEnumerator WearBelt(Player player, Storable ls, Action<GameObject> belt, Action<Pocket> pocket, Action<string> named)
        {
            var slot = player?.wearableSlots?.belt;
            if (slot == null) { Log("quick belt slot not tried: the player has no belt slot"); yield break; }
            if (slot.Occupied)
            {
                // the belt the player wears (it stays on): the pockets the hand reaches, those of its worn picture, else its own
                var worn0 = slot.GetMainStored();
                var wear0 = worn0 != null ? worn0.wearable : null;
                var all0 = slot.GetComponentsInChildren<Pocket>(true).Concat(wear0 != null ? wear0.pockets : new Pocket[0]).Where(p => p != null).Distinct().ToList();
                var q = all0.Where(p => p.isActiveAndEnabled && !p.Occupied && p.CanStore(ls)).OrderBy(p => p.virtualPocket ? 0 : 1).FirstOrDefault();
                Log($"quick belt slot: the player wears {(worn0 != null ? worn0.name : "a belt")}, its pockets: " + string.Join(", ", all0.Select(p => $"{p.name} ({p.tag}) {p.size}{(p.virtualPocket ? " on the worn belt" : "")}{(p.Occupied ? " full" : "")}, takes the laser {p.CanStore(ls)}").ToArray()));
                if (q != null) { named(worn0 != null ? worn0.name : "the worn belt"); pocket(q); }
                else Log("quick belt slot not tried: no free pocket of the worn belt takes the laser");
                yield break;
            }
            var defs = new List<ItemDef>();
            try
            {
                defs = ContentLoadManager.GetAssetsOfType<ItemDef>().Where(d => d != null && d.TryGetProperty<ItemWearableDef>(out var w) && w.slot == ItemWearableDef.Slot.Belt &&
                                                                               d.TryGetProperty<ItemStorableDef>(out _)).Take(8).ToList();
            }
            catch (Exception e) { Log("looking for a belt: " + e.Message); }
            var tried = new List<string>();
            foreach (var d in defs)
            {
                GameObject g = null; bool done = false;
                SpawnInto(d, player.Head.position + Flat(player.Head.forward) * 0.5f, x => { g = x; done = true; });
                float t0 = Time.realtimeSinceStartup;
                while (!done && Time.realtimeSinceStartup - t0 < 30f) yield return null;
                var wear = g != null ? g.GetComponent<Wearable>() : null;
                var st = g != null ? g.GetComponent<Storable>() : null;
                if (wear == null || st == null || wear.pockets.Length == 0 || !slot.CanStore(st))
                {
                    tried.Add($"{d.name} ({(g == null ? "not spawned" : wear == null ? "not wearable" : wear.pockets.Length == 0 ? "no pockets" : "the slot does not take it")})");
                    if (g != null) Destroy(g);
                    continue;
                }
                try { slot.Store(st, false); } catch (Exception e) { Log("wearing the belt: " + e.Message); }
                yield return StartCoroutine(WaitGame(0.5f));
                // the pockets the hand reaches: those of the worn picture (virtual pockets), else the belt's own
                var worn = slot.GetComponentsInChildren<Pocket>(true).Concat(wear.pockets).Where(p => p != null).Distinct().ToList();
                var p0 = worn.Where(p => p.isActiveAndEnabled && !p.Occupied && p.CanStore(ls)).OrderBy(p => p.virtualPocket ? 0 : 1).FirstOrDefault();
                Log($"quick belt slot: {d.name} worn {st.IsInStorage}, its pockets: " + string.Join(", ", worn.Select(p => $"{p.name} ({p.tag}) {p.size}{(p.virtualPocket ? " on the worn belt" : "")}, takes the laser {p.CanStore(ls)}").ToArray()));
                if (p0 != null) { belt(g); named(d.name); pocket(p0); yield break; }
                tried.Add(d.name + " (no pocket takes the laser)");
                try { if (st.IsInStorage) st.inStorage.Remove(st); } catch (Exception e) { Log("taking the belt off: " + e.Message); }
                Destroy(g);
                yield return null;
            }
            Log("quick belt slot not tried: " + (defs.Count == 0 ? "no belt with storage in the content" : "none fits: " + string.Join("; ", tried.ToArray())));
        }

        /// <summary>a storage grid that takes the laser: one of the level's, else the first grid of a backpack of the game's</summary>
        IEnumerator FindGrid(Storable ls, Vector3 at, Action<GameObject> pack, Action<GridStorage> grid)
        {
            var g0 = FindObjectsByType<GridStorage>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).FirstOrDefault(g => g != null && g.isActiveAndEnabled && g.CanStore(ls, true));
            if (g0 != null) { Log($"storage grid: the level's {g0.name}"); grid(g0); yield break; }
            var defs = new List<ItemDef>();
            try
            {
                defs = ContentLoadManager.GetAssetsOfType<ItemDef>().Where(d => d != null && d.TryGetProperty<ItemWearableDef>(out var w) && w.slot == ItemWearableDef.Slot.Backpack).Take(8).ToList();
            }
            catch (Exception e) { Log("looking for a backpack: " + e.Message); }
            var tried = new List<string>();
            foreach (var d in defs)
            {
                GameObject g = null; bool done = false;
                SpawnInto(d, at + Vector3.up * 0.3f, x => { g = x; done = true; });
                float t0 = Time.realtimeSinceStartup;
                while (!done && Time.realtimeSinceStartup - t0 < 30f) yield return null;
                var bag = g != null ? g.GetComponent<Bag>() : null;
                if (bag != null)
                {
                    var rb = g.GetComponent<Rigidbody>();
                    if (rb != null) rb.isKinematic = true;
                    try { bag.SetOpen(true, false, false); } catch (Exception e) { Log("opening the backpack: " + e.Message); }
                    yield return StartCoroutine(WaitGame(0.5f));
                    var found = bag.storageGrids?.Select(b => b?.grid).FirstOrDefault(x => x != null && x.CanStore(ls, true));
                    if (found != null)
                    {
                        Log($"storage grid: {found.name} of the backpack {d.name} ({bag.storageGrids.Length} grid(s))");
                        pack(g); grid(found);
                        yield break;
                    }
                }
                tried.Add($"{d.name} ({(g == null ? "not spawned" : bag == null ? "no bag" : "no grid takes the laser")})");
                if (g != null) Destroy(g);
            }
            Log("storage grid not tried: the level has none, and " + (defs.Count == 0 ? "the content has no backpack" : "no backpack fits: " + string.Join("; ", tried.ToArray())));
        }

        /// <summary>a picture in a pocket: measured, shown (bigger than 1 cm), its center as a share of its size, and the
        /// item's beam and rail-up directions in the pocket's frame</summary>
        sealed class Pic { public bool Ok, Shown, Pointed; public Vector3 Share, Beam, Up; }

        static Pic Measure(Pocket p, Storable st, F45Light fl, Vector3 beamLocal, Vector3 upLocal, out int rends, out bool cone, out string note)
        {
            var r = new Pic();
            r.Ok = Picture(p, fl, out r.Share, out rends, out cone, out r.Shown, out note);
            var go = ProxyField?.GetValue(p) as GameObject;
            if (go != null && st != null && st.PocketOrigin != null)
            {
                // the picture is made at the item's pocket origin and turned by the pocket: the item's own frame is the
                // picture's turn without the origin's
                var item = Quaternion.Inverse(p.transform.rotation) * go.transform.rotation * Quaternion.Inverse(st.PocketOrigin.localRotation);
                r.Beam = item * beamLocal; r.Up = item * upLocal; r.Pointed = true;
                note += $", pointing {F45Lights.Fmt(r.Beam)}, up {F45Lights.Fmt(r.Up)} in the pocket's frame";
            }
            return r;
        }

        /// <summary>the storage stage's own limit. It takes about 25 s of game time (the laser controls 4 s, a belt and a
        /// backpack spawned 2 s, the mounted light taken off 2 s, each light about 3 s), and a few seconds more for the
        /// spawns' loading. Every wait in it ends by itself within 30 s of real time (WaitGame and the spawn waits), so a
        /// stuck step is a failed check long before this limit</summary>
        const float StorageStageLimit = 180f;

        /// <summary>runs a part of the stage so that an error in it ends that part with a failed check and the stage goes on.
        /// A coroutine that throws ends silently, and one that waits on it (yield return StartCoroutine) then waits forever:
        /// that was the third run's stall.</summary>
        IEnumerator Safe(IEnumerator part, string what)
        {
            while (true)
            {
                object step;
                try
                {
                    if (!part.MoveNext()) yield break;
                    step = part.Current;
                }
                catch (Exception e)
                {
                    Check(what + ": ran to its end without an error", false, e.GetType().Name + ": " + e.Message + " (the rest of it is skipped)");
                    Plugin.Log.LogWarning("[F45] " + what + ": " + e);
                    yield break;
                }
                yield return step;
            }
        }

        /// <summary>the gun moved and held still by its body as it is now: the gun's Rigidbody is made again whenever an
        /// attachment comes off it, so a reference read earlier may be a destroyed one</summary>
        static void MoveGun(GameObject gun, Vector3 at)
        {
            if (gun == null) return;
            gun.transform.position = at;
            var rb = gun.GetComponent<Rigidbody>();
            if (rb != null) { rb.isKinematic = true; rb.position = at; }
            Physics.SyncTransforms();
        }

        /// <summary>the game's laser stored in the pocket and taken out by the hand, its picture measured meanwhile</summary>
        IEnumerator LaserInPocket(Pocket p, Storable ls, Vector3 beamLocal, Vector3 upLocal, InteractionHand hand, Action<Pic> result)
        {
            try { p.Store(ls, true, false, true); } catch (Exception e) { Log("Store (laser): " + e.Message); }
            yield return StartCoroutine(WaitGame(1f));
            var pic = Measure(p, ls, null, beamLocal, upLocal, out _, out _, out string note);
            Log($"the laser in {p.name}: stored {ls.IsInStorage}, picture {note}");
            result(pic);
            try { p.GrabbedPocket(hand); } catch (Exception e) { Log("GrabbedPocket (laser): " + e.Message); }
            yield return StartCoroutine(WaitGame(0.3f));
            Log($"the laser taken out of {p.name}: the hand holds {(hand.HoldingInteractable != null ? hand.HoldingInteractable.name : "nothing")} by {(hand.grabInfo.grabPoint != null ? hand.grabInfo.grabPoint.name : "no grip")}");
        }

        /// <summary>the light's picture in the pocket against the laser's there: never the beam's cone, and, when the pocket
        /// shows its contents, centered at the same share of its size as the laser's (within 0.1) and pointing the same way
        /// (its beam within 5 degrees of the laser's; the rail-up is logged)</summary>
        static bool PictureAsLaser(Pocket p, F45Light fl, Dictionary<Pocket, Pic> laserPics, out string note)
        {
            var beam = fl.Light != null ? Quaternion.Inverse(fl.transform.rotation) * fl.Light.transform.forward : Vector3.forward;
            var pic = Measure(p, fl.Storable, fl, beam, Vector3.up, out int rends, out bool cone, out string pnote);
            laserPics.TryGetValue(p, out var lp);
            bool compare = lp != null && lp.Ok && lp.Shown;
            float beamA = compare && pic.Pointed && lp.Pointed ? Vector3.Angle(pic.Beam, lp.Beam) : -1f;
            float upA = compare && pic.Pointed && lp.Pointed ? Vector3.Angle(pic.Up, lp.Up) : -1f;
            bool placed = !compare || (pic.Ok && pic.Shown && (pic.Share - lp.Share).magnitude < 0.1f && beamA >= 0f && beamA < 5f);
            note = $"picture {pnote}; the laser's " + (lp == null || !lp.Ok ? "not measured" : !lp.Shown ? "not shown either (the pocket draws none that can be seen), so placement is not compared" :
                   $"centered at {F45Lights.Fmt(lp.Share)} of its size, pointing {F45Lights.Fmt(lp.Beam)}, up {F45Lights.Fmt(lp.Up)}; beam {beamA:F1} and up {upA:F1} degrees apart (pass: center within 0.1, beam under 5 degrees; the up is reported: the pocket may roll a differently shaped body about its length)");
            return !cone && placed && (!pic.Ok || rends > 0);
        }

        /// <summary>a light put down kinematic, 0.5 m above and beside the player's front spot, away from any rail</summary>
        static void Park(F45Light fl, Vector3 front, int k)
        {
            if (fl.RB != null) fl.RB.isKinematic = true;
            var at = front + Vector3.up * 0.5f + Vector3.right * (0.15f * (k + 1));
            fl.transform.position = at;
            if (fl.RB != null) fl.RB.position = at;
            Physics.SyncTransforms();
        }

        /// <summary>the pocket's picture of what it holds: its renderers' center in the pocket's frame as a share of their
        /// size (comparable between items of different sizes), whether the light's beam cone is in it</summary>
        static bool Picture(Pocket p, F45Light fl, out Vector3 share, out int rends, out bool cone, out bool shown, out string note)
        {
            share = Vector3.zero; rends = 0; cone = false; shown = false;
            var go = ProxyField?.GetValue(p) as GameObject;
            if (go == null) { note = "none drawn"; return false; }
            var rs = go.GetComponentsInChildren<Renderer>(true);
            rends = rs.Length;
            var coneMats = fl != null && fl.Parts != null ? new HashSet<Material>(fl.Parts.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null)) : new HashSet<Material>();
            cone = rs.Any(r => r.sharedMaterials.Any(m => m != null && coneMats.Contains(m)));
            bool any = false; var b = new Bounds();
            foreach (var r in rs)
            {
                var wb = r.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = p.transform.InverseTransformPoint(wb.center + Vector3.Scale(wb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1)));
                    if (!any) { b = new Bounds(c, Vector3.zero); any = true; } else b.Encapsulate(c);
                }
            }
            if (!any) { note = "no renderers"; return false; }
            share = new Vector3(b.center.x / Mathf.Max(1e-4f, b.size.x), b.center.y / Mathf.Max(1e-4f, b.size.y), b.center.z / Mathf.Max(1e-4f, b.size.z));
            shown = b.size.magnitude >= 0.01f;      // under 1 cm: shrunk to nothing (a pocket that does not show its contents)
            note = $"{rends} renderers, beam cone {(cone ? "IN IT" : "left out")}, {(shown ? "shown" : "shrunk to nothing")}, center {F45Lights.Fmt(b.center)} m in the pocket's frame, size {F45Lights.Fmt(b.size)} m, center at {F45Lights.Fmt(share)} of the size";
            return true;
        }

        static string Answers(Storable cs) =>
            $"pocket {cs.GetAllowPocket()} {cs.GetPocketSize()}, grid {cs.GetGridSize()}, spawn lock {cs.CanSpawnLock()}, harness {cs.CanHarness()}, view axis {cs.GetGridFlatAxis()}";

        static string Origin(Storable s) => s.PocketOrigin == null ? "no pocket origin" : $"pocket origin {F45Lights.Fmt(s.PocketOrigin.localPosition)} turned {F45Lights.Fmt(s.PocketOrigin.localRotation.eulerAngles)}";

        static string Describe(Storable s)
        {
            var d = s.Def;
            string def = d == null ? "no definition" : $"pockets {d.AllowPocket}, pocket size {d.PocketSize}, spawn lock {d.AllowSpawnLock}, harness {d.AllowHarness}, grid {d.GridSize}, face forward {d.ForceFaceForwardInGrid}, view axis {(d.Item != null ? d.Item.ViewAxis.ToString() : "no item")}";
            var thr = s.GetComponent<Throwable>();
            return $"{def}, {Origin(s)}, grip out {(thr != null && thr.preferredGrabPoint != null ? thr.preferredGrabPoint.name : "none")}";
        }

        /// <summary>every saved object in a save that is an item of this mod (its ItemDef reference has this mod's content
        /// module in it). Other text naming the module (a component's own state) is logged, not counted: the Vendo may
        /// remember the last item it showed, which is not a saved light.</summary>
        List<string> Named(object save)
        {
            var objects = new List<string>();
            var texts = new List<string>();
            Look(save, objects, texts, new HashSet<object>(new ByReference()), 0);
            if (texts.Count > 0) Log("text naming " + ModMark + " in a save (not a saved object): " + string.Join(", ", texts.Distinct().Take(5).ToArray()));
            return objects;
        }

        static void Look(object o, List<string> objects, List<string> texts, HashSet<object> seen, int depth)
        {
            if (o == null || depth > 40) return;
            if (o is string text) { if (text.IndexOf(ModMark, StringComparison.OrdinalIgnoreCase) >= 0) texts.Add(text); return; }
            if (o is CompoundObjectState.ObjectState os)
            {
                string r = null;
                try { r = os.ItemDef.RefId; } catch (Exception) { }
                if (r != null && r.IndexOf(ModMark, StringComparison.OrdinalIgnoreCase) >= 0) objects.Add(r);
            }
            var t = o.GetType();
            // live objects and assets, types, and handlers are not save data
            if (t.IsPrimitive || t.IsEnum || o is UnityEngine.Object || o is Delegate || o is MemberInfo || t.IsPointer) return;
            if (!t.IsValueType && !seen.Add(o)) return;
            if (o is IEnumerable e) { foreach (var x in e) Look(x, objects, texts, seen, depth + 1); return; }
            for (var x = t; x != null && x != typeof(object); x = x.BaseType)
                foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType.IsPointer) continue;
                    object v;
                    try { v = f.GetValue(o); } catch (Exception) { continue; }
                    Look(v, objects, texts, seen, depth + 1);
                }
        }

        sealed class ByReference : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }
    }
}

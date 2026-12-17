// F45-Redux 4.3: the flashlights (src/Lights.cs) in the player's storage as the game's own rail laser, Laser_Nstar (the
// owner's rule): pockets, quick belt slots, and storage grids take them as they take the laser.
//
//   Asking    A hand stores only what has a Storable (InteractionHand.HoldingStorable, from Throwable.Storable). A pocket
//             or a quick belt slot takes it by Storable.GetAllowPocket and GetPocketSize (Pocket.IsCompatible), a grid by
//             GetGridSize, and the B press over a pocket asks CanSpawnLock and CanHarness. All of them read Storable.Def,
//             which Storable.Awake takes from the item's SerializableObjectRoot. The lights have none (Lights.cs, "Saving").
//   Defining  One stand-in ItemDef for all lights, with a copy of the laser's ItemStorableDef and the laser's view axis
//             (ItemDef._viewAxis, which GetGridFlatAxis reads through Def.Item). It is never registered and has no RefId.
//             It is made again after each content initialization. Its spawn lock is off, as the laser's is, and stays off
//             if the laser's ever changes: the lock hands out a copy made through a save, and a light saves as nothing.
//   Setting   Def has a private setter, and Storable.Awake sets it to null for an object without a SerializableObjectRoot.
//             It is set right after the light is switched on (F45LightKit.Build) and again from F45Light.Start. A light
//             whose Def cannot be set loses its Storable: the game reads Def of a gun's attachments without a check
//             (Storable.CanSpawnLock and CanHarness), so a bare one would throw when the gun it is on is holstered.
//   Picture   Storable.PocketOrigin places the picture a pocket draws of it. The laser's, in the rail's frame, is moved
//             onto each light by its own bounds, as the laser's sits in the laser's bounds (the grab point's way,
//             F45Light.AddGrip), and turned as the laser's. Until the laser's prefab is in, the light's center, unturned.
//             The LightParts object carries the game's HideInProxyRenderer: a pocket draws transparent parts, and the
//             laser's beam (a LineRenderer) is never in its picture, so the light's cone is left out too.
//   Lit       The game switches a stored item off (Pocket and GridStorage make its object inactive), so the beam goes dark
//             in storage, as the laser's does. The light keeps its setting and shines again when taken out, as the laser.
//   Saving    Unchanged. A pocket or a slot holding a light saves as empty, a grid cell with no contents, and a gun
//             holstered with a light on it saves without the light. A light stored when the level is left is removed as
//             the game fades out (FLSceneManager.BeforeSceneExit), so it is gone with the level as a loose one is. A gun with a light on it cannot be spawn locked, as with the laser on it.
using System;
using System.Linq;
using System.Reflection;
using Footlong;
using Footlong.Content;
using UnityEngine;

namespace F45Redux
{
    internal static class F45LightStorage
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static bool probed;
        static MethodInfo defSetter;
        static FieldInfo viewAxis, allowSpawnLock;
        static FieldInfo[] storableFields;
        /// <summary>why the lights are not stored, or null</summary>
        internal static string Missing;
        static ItemStorableDef standIn;
        static ItemDef standInFrom;
        static int inits, standInInit = -1;
        internal static string State = "not made yet";
        internal static int Made, Failed;

        /// <summary>from Plugin.Activate: the stand-in is made again after each content initialization</summary>
        internal static void Hook()
        {
            ContentLoadManager.InitializationComplete += () => inits++;
            FLSceneManager.BeforeSceneExit += BeforeSceneExit;
        }

        internal static int ExitRemoved;

        /// <summary>a light in one of the player's pockets or a grid when the level is left goes now, while the screen is
        /// faded out, rather than with the level's objects as it is unloaded (a loose light's way, the one the self-test
        /// had always passed through): its Storable empties the pocket as it goes. The player's state is saved before this
        /// (FLSceneManager: SavePlayerState, then BeforeSceneExit), and the pocket saves as empty either way. A light on a
        /// holstered gun stays on it and goes with the gun.</summary>
        static void BeforeSceneExit()
        {
            try
            {
                int n = 0;
                foreach (var l in F45Lights.Live.ToList())
                {
                    if (l == null || l.Storable == null || !l.Storable.IsInStorage) continue;
                    UnityEngine.Object.Destroy(l.gameObject);
                    n++;
                }
                ExitRemoved += n;
                if (n > 0) Plugin.Log.LogInfo($"[F45] flashlights: {n} in the player's storage removed as the level is left");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlights: leaving the level: " + e.Message); }
        }

        static bool Probe()
        {
            if (probed) return Missing == null;
            probed = true;
            try
            {
                var def = typeof(Storable).GetProperty("Def", Inst);
                defSetter = def != null && def.PropertyType == typeof(ItemStorableDef) ? def.GetSetMethod(true) : null;
                viewAxis = typeof(ItemDef).GetField("_viewAxis", Inst);
                storableFields = typeof(ItemStorableDef).GetFields(Inst | BindingFlags.DeclaredOnly);
                allowSpawnLock = storableFields.FirstOrDefault(f => f.Name == "allowSpawnLock");
                if (defSetter == null) Missing = "Storable.Def";
                else if (typeof(Storable).GetField("PocketOrigin") == null) Missing = "Storable.PocketOrigin";
                else if (viewAxis == null) Missing = "ItemDef._viewAxis";
                else if (allowSpawnLock == null) Missing = "ItemStorableDef.allowSpawnLock";
                else foreach (var n in new[] { "allowPocket", "pocketSize", "allowHarness", "gridSize" })
                        if (!storableFields.Any(f => f.Name == n)) { Missing = "ItemStorableDef." + n; break; }
            }
            catch (Exception e) { Missing = e.GetType().Name + ": " + e.Message; }
            if (Missing != null)
            {
                State = "this game build has no " + Missing + ", which storing the flashlights needs";
                Plugin.Log.LogWarning("[F45] flashlights cannot be put into pockets, quick belt slots, or storage: " + State);
            }
            return Missing == null;
        }

        /// <summary>the laser's storage on the stand-in ItemDef, or null (the reason in State)</summary>
        internal static ItemStorableDef StandIn()
        {
            if (!Probe()) return null;
            var laser = ExternalReference<ItemDef>.Create(F45Lights.PoseItem).GetAsset();
            if (standIn != null && standInInit == inits && standInFrom == laser) return standIn;
            standIn = null;
            if (laser == null) { State = "the game's Laser_Nstar is not in the content system"; return null; }
            if (!laser.TryGetProperty<ItemStorableDef>(out var src) || src == null) { State = "the game's Laser_Nstar is not stored by the game"; return null; }
            var item = ScriptableObject.CreateInstance<ItemDef>();
            item.name = "F45 flashlight storage as " + laser.name;
            item.hideFlags = HideFlags.DontUnloadUnusedAsset;
            viewAxis.SetValue(item, viewAxis.GetValue(laser));
            var store = item.AddProperty<ItemStorableDef>();
            store.hideFlags = HideFlags.DontUnloadUnusedAsset;
            foreach (var f in storableFields) f.SetValue(store, f.GetValue(src));
            allowSpawnLock.SetValue(store, false);
            standIn = store; standInFrom = laser; standInInit = inits;
            State = $"as {laser.name}: pockets {store.AllowPocket}, pocket size {store.PocketSize}, grid {store.GridSize}, harness {store.AllowHarness}, " +
                    $"face forward {store.ForceFaceForwardInGrid}, view axis {item.ViewAxis}, spawn lock {store.AllowSpawnLock} (the laser's {src.AllowSpawnLock})";
            Plugin.Log.LogInfo("[F45] flashlights are stored " + State);
            return standIn;
        }

        /// <summary>a Storable for a light the player has, added while it is still off (before its activation). Nothing is
        /// added when the laser is not stored by the game.</summary>
        internal static void Add(F45LightKit kit, F45Light l)
        {
            try
            {
                var def = StandIn();
                if (def == null) { l.StorageNote = State; return; }
                var s = l.gameObject.AddComponent<Storable>();
                l.Storable = s;
                l.StorableDef = def;
                if (l.Parts != null && l.Parts.GetComponent<HideInProxyRenderer>() == null) l.Parts.AddComponent<HideInProxyRenderer>();
                Place(kit, l);
            }
            catch (Exception e)
            {
                l.StorageNote = "adding its Storable: " + e.Message;
                Plugin.Log.LogWarning("[F45] flashlight storage: " + l.StorageNote);
                Drop(l);
            }
        }

        /// <summary>Storable.Def set once Storable.Awake has run; from Build after its activation and from F45Light.Start</summary>
        internal static void Fit(F45Light l)
        {
            if (l == null || l.Storable == null || l.StorableDef == null || l.Storable.Def == l.StorableDef) return;
            try
            {
                defSetter.Invoke(l.Storable, new object[] { l.StorableDef });
                if (l.Storable.Def != l.StorableDef) throw new InvalidOperationException("the definition did not stay");
                Made++;
                l.StorageNote = "stored as the game's laser";
            }
            catch (Exception e)
            {
                // a Storable without a definition breaks the game's checks of a gun it is mounted on: it goes
                Failed++;
                l.StorageNote = "its storage definition could not be set (" + (e.InnerException ?? e).Message + "): not storable";
                Plugin.Log.LogWarning("[F45] flashlight " + l.Def?.name + ": " + l.StorageNote);
                Drop(l);
            }
        }

        static void Drop(F45Light l)
        {
            if (l.Storable != null) UnityEngine.Object.DestroyImmediate(l.Storable);
            l.Storable = null;
            l.StorableDef = null;
        }

        /// <summary>its PocketOrigin: the laser's, moved onto this light by the two bodies' bounds in the rail's frame (the
        /// light's root is its rail frame), turned as the laser's. Without the laser's prefab, the light's center.</summary>
        internal static void Place(F45LightKit kit, F45Light l)
        {
            if (l == null || l.Storable == null || l.Def == null) return;
            var ours = Bounds(l.Def);
            if (kit == null || !kit.HasPocketOrigin)
            {
                l.Storable.PocketOrigin = new LocalPoint(ours.center, Quaternion.identity);
                l.PocketNote = "the light's center (the laser's pocket origin is not read)";
                return;
            }
            var lb = kit.PoseItemBounds;
            var p = kit.PocketInMount.position;
            var t = new Vector3(Share(p.x, lb.min.x, lb.size.x), Share(p.y, lb.min.y, lb.size.y), Share(p.z, lb.min.z, lb.size.z));
            var pos = ours.min + Vector3.Scale(t, ours.size);
            l.Storable.PocketOrigin = new LocalPoint(pos, kit.PocketInMount.rotation);
            l.PocketNote = $"{F45Lights.Fmt(pos)} m, turned {F45Lights.Fmt(kit.PocketInMount.rotation.eulerAngles)} (at {F45Lights.Fmt(t)} of its bounds, as the laser's)";
        }

        static float Share(float v, float min, float size) => size > 1e-4f ? (v - min) / size : 0.5f;

        internal static Bounds Bounds(LightDef d)
        {
            var b = new Bounds();
            if (d.bounds != null && d.bounds.Length == 6) b.SetMinMax(new Vector3(d.bounds[0], d.bounds[1], d.bounds[2]), new Vector3(d.bounds[3], d.bounds[4], d.bounds[5]));
            return b;
        }
    }
}

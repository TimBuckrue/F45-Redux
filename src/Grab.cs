// Friendly 45 Range: H3VR's props grabbed with the game's own hands, as H3VR allows (FVRPhysicalObject):
//   - grabbable unless the vault element is IsPickupLocked (pots, pigeons, cans, the 10-inch plate, the clay thrower,
//     and the standees; not the gong, rods, tables, or bin);
//   - a kinematic-locked object (the standees) can be grabbed: H3VR makes its body dynamic while held and kinematic
//     again where it is let go (BeginInteraction / EndInteraction);
//   - a shattering object is released from the hand and can no longer be picked up (UberShatterable.Shatter: O).
// H3VR2's own recipe for a runtime grabbable (MultiGrabInstance / MeatmasTree, see DESIGN.md 2.5): Rigidbody (gravity set
// before), colliders, then Throwable (adds Interactable; Throwable implements the distance grab). Grab points with a
// borrowed H3VR2 hand pose are added afterwards by src/Grips.cs (2.9); a prop without one (switched off in the grips
// file, or the standees and the clay thrower) is held where the hand took it ("free grab"). Hands find candidates by
// overlap on their hover mask through the
// collider's attachedRigidbody, so a trigger box on layer 7 (InteractionTrigger, which collides with nothing; the game's
// own runtime grab proxies use it) is added in case the hover mask does not include the props' physics layer.
using System;
using System.Collections.Generic;
using System.Linq;
using Footlong;
using UnityEngine;

namespace Friendly45Range
{
    public class F45Grabbable : MonoBehaviour
    {
        public Rigidbody RB;
        public Throwable Throwable;
        public Interactable Interactable;
        public BoxCollider GrabVolume;
        public bool KinematicLocked;
        public bool Broken;
        internal static int Grabs;
        // Revision 2.9: the prop's grab points (src/Grips.cs); none = the game's free hold
        internal string PropId;
        internal readonly List<GrabPoint> GripPoints = new List<GrabPoint>();
        internal GripSetting GripSetting;
        internal string GripNote = "free hold";

        internal void Hook()
        {
            if (Interactable == null) return;
            Interactable.OnFirstGrab += OnFirstGrab;
            Interactable.OnLastDrop += OnLastDrop;
        }

        void OnFirstGrab(InteractionHand hand)
        {
            Grabs++;
            if (KinematicLocked && RB != null) RB.isKinematic = false;      // H3VR: BeginInteraction
        }

        void OnLastDrop(InteractionHand hand)
        {
            if (KinematicLocked && RB != null)                                // H3VR: EndInteraction, frozen where let go
            {
                RB.linearVelocity = Vector3.zero; RB.angularVelocity = Vector3.zero;
                RB.isKinematic = true;
            }
            try { F45Grips.Current?.OnDropped(this); } catch (Exception) { }
        }

        /// <summary>H3VR's UberShatterable.Shatter / SodaCan.Explode: out of the hand, no longer grabbable</summary>
        public void Break()
        {
            if (Broken) return;
            Broken = true;
            try
            {
                if (Interactable != null)
                {
                    if (Interactable.IsBeingHeld) Interactable.ForceDrop();
                    Interactable.grabAllowed = false;
                    Interactable.enabled = false;
                }
                if (Throwable != null) { Throwable.distantGrabbable = false; Throwable.enabled = false; }
                if (GrabVolume != null) GrabVolume.enabled = false;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] releasing a breaking prop: " + e.Message); }
        }

        void OnDestroy()
        {
            if (Interactable != null) { Interactable.OnFirstGrab -= OnFirstGrab; Interactable.OnLastDrop -= OnLastDrop; }
        }
    }

    /// <summary>H3VR2's distance grab (InteractionHand.DistanceGrab) teleports the object to TargetItemPosition, which
    /// for an object without a GrabPoint is the pose it had relative to the hand when grabbed (grabInfo.interactablePos):
    /// for a remote grab, where it already was, so it stayed out there ("like a gravity gun", 2.5). After the game's
    /// own grab, a prop of this level is brought into the hand: the point of its colliders nearest the palm is put on
    /// the palm (H3VR's props have no grab points either; H3VR pulled them to the hand), and the hand holds it there.
    /// Since 2.9 most props have grab points (src/Grips.cs): then the game's own DistanceGrab already brings the grab
    /// point to the hand (TargetItemPosition with a GrabPoint), and this steps aside (grabInfo.grabPoint is set).</summary>
    internal static class DistanceGrabFix
    {
        internal static int Pulled;
        internal static string Last;

        internal static void After(InteractionHand hand)
        {
            try
            {
                if (hand == null || !hand.IsHoldingSomething || hand.grabInfo.grabPoint != null) return;
                var inter = hand.HoldingInteractable;
                var g = inter != null ? inter.GetComponent<F45Grabbable>() : null;
                if (g == null || g.RB == null) return;
                Vector3 palm = hand.animator != null ? hand.animator.GetUnanimatedPalmPosition() : hand.transform.position;
                var rb = g.RB;
                Physics.SyncTransforms();
                // the grip: the prop's surface point nearest the palm (its near side, as seen from the hand)
                Vector3 grip = rb.worldCenterOfMass; float best = float.MaxValue;
                foreach (var c in rb.GetComponentsInChildren<Collider>(false))
                {
                    if (c.isTrigger || c.attachedRigidbody != rb) continue;
                    Vector3 q;
                    try { q = c.ClosestPoint(palm); } catch (Exception) { q = c.bounds.ClosestPoint(palm); }
                    float d = (q - palm).sqrMagnitude;
                    if (d < best) { best = d; grip = q; }
                }
                var objPos = inter.transform.position;
                var newPos = objPos + (palm - grip);
                hand.grabInfo.interactablePos = hand.transform.InverseTransformPoint(newPos);
                hand.grabInfo.easeIn = 1f;
                var rot = inter.transform.rotation;
                rb.position = newPos; rb.rotation = rot;
                inter.transform.SetPositionAndRotation(newPos, rot);
                rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                Pulled++;
                Last = $"{inter.name}: from {objPos} to {newPos} (grip point {grip}, palm {palm}, {Vector3.Distance(objPos, newPos):F2} m)";
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] distance grab: " + e.Message); }
        }
    }

    public partial class LevelBuilder
    {
        internal const int InteractionTriggerLayer = 7;
        internal readonly List<F45Grabbable> Grabbables = new List<F45Grabbable>();
        internal string GrabNotes = "";

        void BuildGrabbing(BodySet s, List<BodyInfo> list)
        {
            foreach (var b in list)
            {
                if (!b.prop || b.shardOf != null || !b.pickup) continue;
                if (!s.Bodies.TryGetValue(b.path, out var rb) || rb == null) continue;
                var go = rb.gameObject;
                bool kin = b.kinematicLocked && !s.Unlocked;     // H3VR's ThingFlinger unlocks what it throws
                // the props' own colliders stay on Default (0); a grab volume on InteractionTrigger (7) around them
                var cols = go.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger && c.attachedRigidbody == rb).ToList();
                BoxCollider vol = null;
                if (cols.Count > 0)
                {
                    var wb = cols[0].bounds; foreach (var c in cols) wb.Encapsulate(c.bounds);
                    var vgo = new GameObject("F45 grab volume");
                    vgo.layer = InteractionTriggerLayer;
                    vgo.transform.SetParent(go.transform, false);
                    vol = vgo.AddComponent<BoxCollider>();
                    vol.isTrigger = true;
                    var lc = go.transform.InverseTransformPoint(wb.center);
                    var ls = go.transform.InverseTransformVector(wb.size);
                    vol.center = lc;
                    vol.size = new Vector3(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z));
                }
                bool wasKin = rb.isKinematic;
                rb.useGravity = b.gravity;                     // Throwable.Awake reads it
                var thr = go.AddComponent<Throwable>();        // [RequireComponent(Interactable)]
                var inter = go.GetComponent<Interactable>();
                thr.distantGrabbable = true;                   // H3VR: DistantGrabbable (default true)
                thr.canDistantGrabWhileKinematic = kin;        // H3VR: a kinematic-locked object is distance-grabbable too
                rb.isKinematic = wasKin;
                var g = go.AddComponent<F45Grabbable>();
                g.RB = rb; g.Throwable = thr; g.Interactable = inter; g.GrabVolume = vol; g.KinematicLocked = kin;
                g.PropId = go.GetComponent<F45Prop>()?.Id;
                g.Hook();
                foreach (var sh in go.GetComponents<F45Shatter>()) if (sh.Info.hasObject) sh.Grab = g;
                var can = go.GetComponent<F45SodaCan>(); if (can != null) can.Grab = g;
                s.Grabbables.Add(g);
                // a thrown copy gets the level's grab points at once (the level's own props: F45Grips.Setup, after the build)
                if (!s.Level) try { F45Grips.Current?.Register(g); } catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] grips on a thrown copy: " + e.Message); }
            }
        }

        /// <summary>the hands' hover mask (what they can find) and whether the props' layers are in it</summary>
        internal static string HandMaskReport(out bool defaultIn, out bool triggerIn)
        {
            defaultIn = triggerIn = false;
            var p = Singleton<Player>.I;
            var h = p != null ? p.LeftInteractionHand : null;
            if (h == null) return "no hand";
            int m = h.HoverMask.value;
            defaultIn = (m & 1) != 0;
            triggerIn = (m & (1 << InteractionTriggerLayer)) != 0;
            return $"hover mask 0x{m:X8} (Default {(defaultIn ? "in" : "out")}, InteractionTrigger {(triggerIn ? "in" : "out")})";
        }
    }
}
